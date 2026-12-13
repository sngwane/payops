using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PayOps.Database.Lookups;

namespace PayOps.BankFile.Data.Formats;

/// <summary>
/// Nedbank 320-character fixed-width EFT payment file writer and ACK/NACK/Unpaid parser.
/// Matches legacy MidTier.BulkPayment NedbankFile / IncomingAckFile / IncomingNackFile / IncomingUnpaidFile byte-for-byte.
/// </summary>
public sealed class NedbankBankFileFormat : IBankFileFormat
{
    public const int RecordLength = 320;
    public string BankCode => "NEDBANK";

    public GeneratedBankFile BuildOutgoingFile(
        OutgoingBankProfileInfo profile,
        DateOnly businessDate,
        IReadOnlyList<OutgoingPaymentItem> items)
    {
        var dateStamp = businessDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var clientProfile = PadField(profile.ClientProfileNumber, '0', 10, rightJustify: true);
        var runningSeq = PadField(profile.RunningSequence.ToString(CultureInfo.InvariantCulture), '0', 6, rightJustify: true);
        var fileSequenceNumber = string.Concat(clientProfile, dateStamp, runningSeq);
        var fileName = $"{profile.EnvironmentPrefix}{profile.ClientIdentifier}I{profile.DailySequence:D3}.D0.SQ320";

        var lines = new List<string>(items.Count + 2)
        {
            BuildHeader(clientProfile, fileSequenceNumber, profile.NominatedAccountNumber, profile.ChargesAccountNumber)
        };

        var mappings = new List<OutgoingTransactionMapping>(items.Count);
        var totalValue = 0m;
        var itemNumber = 1;

        foreach (var item in items)
        {
            var bankFileRef = string.Concat(
                PadField(fileSequenceNumber, '0', 24, rightJustify: true),
                PadField(itemNumber.ToString(CultureInfo.InvariantCulture), '0', 10, rightJustify: true));

            lines.Add(BuildBody(profile, item, bankFileRef));
            mappings.Add(new OutgoingTransactionMapping(item.RecordId, item.IsRejection, bankFileRef));
            totalValue += item.Amount;
            itemNumber++;
        }

        lines.Add(BuildTrailer(items.Count, totalValue));

        var content = string.Join("\r\n", lines) + "\r\n";
        var hash = ComputeSha256(content);
        return new GeneratedBankFile(fileName, fileSequenceNumber, content, hash, mappings);
    }

    public IncomingBankFileType DetectIncomingFileType(string fileName, string clientIdentifier)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return IncomingBankFileType.Unknown;
        if (fileName.Contains("HSOT", StringComparison.OrdinalIgnoreCase))
            return IncomingBankFileType.Ignored;

        var ackPattern = clientIdentifier + "A";
        var nackPattern = clientIdentifier + "N";
        var unpaidPattern = clientIdentifier + "O";

        foreach (var part in fileName.Split('.'))
        {
            if (part.StartsWith(ackPattern, StringComparison.OrdinalIgnoreCase))
                return IncomingBankFileType.Ack;
            if (part.StartsWith(nackPattern, StringComparison.OrdinalIgnoreCase))
                return IncomingBankFileType.Nack;
            if (part.StartsWith(unpaidPattern, StringComparison.OrdinalIgnoreCase))
                return IncomingBankFileType.Unpaid;
        }

        return IncomingBankFileType.Unknown;
    }

    public ParsedAckFile ParseAck(string content)
    {
        var lines = SplitLines(content);
        var fileSeq = string.Empty;
        var fileStatus = string.Empty;
        var trailerReason = string.Empty;
        var transactions = new List<ParsedAckTransaction>();

        foreach (var line in lines)
        {
            if (line.Length < 2)
                continue;

            var recordId = line[..2];
            if (recordId == "01")
            {
                fileSeq = Slice(line, 12, 24).Trim();
            }
            else if (recordId == "02")
            {
                var bankFileRef = Slice(line, 18, 34).Trim();
                var rawStatus = Slice(line, 212, 8).Trim();
                var reason = Slice(line, 220, 98).Trim();
                var mapped = rawStatus.ToUpperInvariant() switch
                {
                    "ACCEPTED" => (TransactionStatusCode?)TransactionStatusCode.Success,
                    "REJECTED" or "UNPAID" => TransactionStatusCode.Rejected,
                    _ => null
                };
                transactions.Add(new ParsedAckTransaction(bankFileRef, mapped, rawStatus, reason));
            }
            else if (recordId == "03")
            {
                fileStatus = Slice(line, 80, 8).Trim();
                trailerReason = Slice(line, 88, 30).Trim();
            }
        }

        return new ParsedAckFile(fileSeq, fileStatus, trailerReason, transactions);
    }

    public ParsedNackFile ParseNack(string content)
    {
        var lines = SplitLines(content);
        var fileSeq = string.Empty;
        var fileStatus = string.Empty;
        var reason = string.Empty;

        foreach (var line in lines)
        {
            if (line.Length < 2)
                continue;

            var recordId = line[..2];
            if (recordId == "01")
                fileSeq = Slice(line, 12, 24).Trim();
            else if (recordId == "03")
            {
                fileStatus = Slice(line, 80, 8).Trim();
                reason = Slice(line, 88, 30).Trim();
            }
        }

        return new ParsedNackFile(fileSeq, fileStatus, reason);
    }

    public ParsedUnpaidFile ParseUnpaid(string content)
    {
        var lines = SplitLines(content);
        var transactions = new List<ParsedUnpaidTransaction>();

        foreach (var line in lines)
        {
            if (line.Length < 4)
                continue;

            var recordType = Slice(line, 2, 2).Trim();
            if (recordType is "01" or "03" || line.StartsWith("01", StringComparison.Ordinal) || line.StartsWith("03", StringComparison.Ordinal))
                continue;

            var bankFileRef = Slice(line, 4, 34).Trim();
            if (string.IsNullOrEmpty(bankFileRef))
                continue;

            var status = Slice(line, 78, 8).Trim();
            var isRedirect = status.Equals("REDIRECT", StringComparison.OrdinalIgnoreCase);
            var reason = Slice(line, 86, 100).Trim();
            var originalAccount = Slice(line, 217, 11).Trim();
            var amountRaw = Slice(line, 229, 12).Trim();
            var amount = long.TryParse(amountRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cents)
                ? cents / 100m
                : 0m;
            var reasonCode = Slice(line, 250, 2).Trim();

            transactions.Add(new ParsedUnpaidTransaction(
                bankFileRef, status, isRedirect, reason, reasonCode, originalAccount, amount));
        }

        return new ParsedUnpaidFile(transactions);
    }

    private static string BuildHeader(
        string clientProfile,
        string fileSequenceNumber,
        string nominatedAccount,
        string chargesAccount)
    {
        var sb = new StringBuilder(RecordLength);
        sb.Append("01");
        sb.Append(clientProfile);
        sb.Append(fileSequenceNumber);
        sb.Append("01");
        sb.Append(PadField(nominatedAccount, '0', 16, rightJustify: true));
        sb.Append(PadField(chargesAccount, '0', 16, rightJustify: true));
        sb.Append(' ', 250);
        return Sanitize(sb.ToString());
    }

    private static string BuildBody(
        OutgoingBankProfileInfo profile,
        OutgoingPaymentItem item,
        string bankFileReference)
    {
        var nominated = string.IsNullOrWhiteSpace(item.ClientNominatedAccount)
            ? profile.NominatedAccountNumber
            : item.ClientNominatedAccount;
        var charges = string.IsNullOrWhiteSpace(item.ClientChargesAccount)
            ? profile.ChargesAccountNumber
            : item.ClientChargesAccount;

        var sb = new StringBuilder(RecordLength);
        sb.Append("02");
        sb.Append(PadField(nominated, '0', 16, rightJustify: true));
        sb.Append(bankFileReference);
        sb.Append(PadField(item.BranchCode, '0', 6, rightJustify: true));
        sb.Append(PadField(item.AccountNumber, '0', 16, rightJustify: true));
        sb.Append(PadField(ToCentsString(item.Amount), '0', 12, rightJustify: true));
        sb.Append(item.ActionDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        sb.Append(PadField(item.BankReference, ' ', 30, rightJustify: false));
        sb.Append(PadField(item.AccountHolderName.ToUpperInvariant().Trim(), ' ', 30, rightJustify: false));
        sb.Append("9999");
        sb.Append("01");
        sb.Append(PadField(charges, '0', 16, rightJustify: true));
        sb.Append(PadField(((int)item.ServiceType).ToString(CultureInfo.InvariantCulture), '0', 2, rightJustify: true));
        sb.Append(' ', 34); // OriginalPaymentReferenceNumber (blank for file type 01)
        sb.Append("  ");    // EntryClass (2 spaces)
        sb.Append(' ', 106);
        return Sanitize(sb.ToString());
    }

    private static string BuildTrailer(int transactionCount, decimal totalValue)
    {
        var sb = new StringBuilder(RecordLength);
        sb.Append("03");
        sb.Append(PadField(transactionCount.ToString(CultureInfo.InvariantCulture), '0', 8, rightJustify: true));
        sb.Append(PadField(ToCentsString(totalValue), '0', 18, rightJustify: true));
        sb.Append(' ', 256); // HashTotal (blank, matching legacy)
        sb.Append(' ', 36);  // Filler
        return Sanitize(sb.ToString());
    }

    public static string ToCentsString(decimal amount)
    {
        var cents = decimal.Truncate(amount * 100m);
        return cents.ToString("0", CultureInfo.InvariantCulture);
    }

    public static string PadField(string? value, char padChar, int length, bool rightJustify)
    {
        var text = value ?? string.Empty;
        if (text.Length >= length)
            return text[..length];
        return rightJustify ? text.PadLeft(length, padChar) : text.PadRight(length, padChar);
    }

    public static string ComputeSha256(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static string Sanitize(string line) => line.Replace('\'', '`');

    private static string[] SplitLines(string content)
        => content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string Slice(string line, int start, int length)
    {
        if (start >= line.Length)
            return string.Empty;
        var available = Math.Min(length, line.Length - start);
        return line.Substring(start, available);
    }
}
