using PayOps.BankFile.Data;
using PayOps.BankFile.Data.Formats;
using PayOps.Database.Lookups;

namespace PayOps.Tests;

public class NedbankFormatTests
{
    private readonly NedbankBankFileFormat _format = new();

    [Fact]
    public void Outgoing_file_matches_legacy_320_char_fixed_width_layout()
    {
        var profile = new OutgoingBankProfileInfo(
            ClientProfileNumber: "12345",
            ClientIdentifier: "AB",
            EnvironmentPrefix: "T",
            RunningSequence: 42,
            DailySequence: 3,
            NominatedAccountNumber: "1100220033",
            ChargesAccountNumber: "1100220044");

        var items = new List<OutgoingPaymentItem>
        {
            new(
                RecordId: 101,
                IsRejection: false,
                BranchCode: "198765",
                AccountNumber: "1234567890",
                Amount: 1234.56m,
                ActionDate: new DateOnly(2026, 12, 15),
                BankReference: "SAL-DEC-001",
                AccountHolderName: "O'Brien John",
                ServiceType: ServiceTypeCode.SDV,
                ClientNominatedAccount: "9900112233",
                ClientChargesAccount: null),
            new(
                RecordId: 202,
                IsRejection: true,
                BranchCode: "250655",
                AccountNumber: "62000000001",
                Amount: 50.00m,
                ActionDate: new DateOnly(2026, 12, 16),
                BankReference: "REFUND-01",
                AccountHolderName: "Client Refund Acc",
                ServiceType: ServiceTypeCode.OneDay,
                ClientNominatedAccount: null,
                ClientChargesAccount: "8800112233")
        };

        var result = _format.BuildOutgoingFile(profile, new DateOnly(2026, 12, 14), items);

        Assert.Equal("TABI003.D0.SQ320", result.FileName);
        Assert.Equal("000001234520261214000042", result.FileSequenceNumber);
        Assert.Equal(2, result.Mappings.Count);
        Assert.Equal("0000012345202612140000420000000001", result.Mappings[0].BankFileReference);
        Assert.Equal("0000012345202612140000420000000002", result.Mappings[1].BankFileReference);

        var lines = result.Content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.All(lines, l => Assert.Equal(320, l.Length));

        // Header checks
        var header = lines[0];
        Assert.Equal("01", header[..2]);
        Assert.Equal("0000012345", header.Substring(2, 10));
        Assert.Equal("000001234520261214000042", header.Substring(12, 24));
        Assert.Equal("01", header.Substring(36, 2));
        Assert.Equal("0000001100220033", header.Substring(38, 16));
        Assert.Equal("0000001100220044", header.Substring(54, 16));

        // Body 1: client nominated override + profile charges fallback + apostrophe sanitization
        var body1 = lines[1];
        Assert.Equal("02", body1[..2]);
        Assert.Equal("0000009900112233", body1.Substring(2, 16));
        Assert.Equal("0000012345202612140000420000000001", body1.Substring(18, 34));
        Assert.Equal("198765", body1.Substring(52, 6));
        Assert.Equal("0000001234567890", body1.Substring(58, 16));
        Assert.Equal("000000123456", body1.Substring(74, 12));
        Assert.Equal("20261215", body1.Substring(86, 8));
        Assert.Equal("SAL-DEC-001".PadRight(30), body1.Substring(94, 30));
        Assert.Equal("O`BRIEN JOHN".PadRight(30), body1.Substring(124, 30));
        Assert.Equal("9999", body1.Substring(154, 4));
        Assert.Equal("01", body1.Substring(158, 2));
        Assert.Equal("0000001100220044", body1.Substring(160, 16));
        Assert.Equal("01", body1.Substring(176, 2));
        Assert.Equal(new string(' ', 34), body1.Substring(178, 34));
        Assert.Equal("  ", body1.Substring(212, 2));

        // Body 2: profile nominated fallback + client charges override + OneDay service type 03
        var body2 = lines[2];
        Assert.Equal("0000001100220033", body2.Substring(2, 16));
        Assert.Equal("0000008800112233", body2.Substring(160, 16));
        Assert.Equal("03", body2.Substring(176, 2));

        // Trailer checks: 2 items, total 1284.56 -> 128456 cents
        var trailer = lines[3];
        Assert.Equal("03", trailer[..2]);
        Assert.Equal("00000002", trailer.Substring(2, 8));
        Assert.Equal("000000000000128456", trailer.Substring(10, 18));
    }

    [Theory]
    [InlineData("T.ABA001.D0.SQ320", "AB", IncomingBankFileType.Ack)]
    [InlineData("T.ABN001.D0.SQ320", "AB", IncomingBankFileType.Nack)]
    [InlineData("T.ABO001.D0.SQ320", "AB", IncomingBankFileType.Unpaid)]
    [InlineData("T.ABA001.HSOT.SQ320", "AB", IncomingBankFileType.Ignored)]
    [InlineData("T.XYZ001.D0.SQ320", "AB", IncomingBankFileType.Unknown)]
    public void Incoming_filename_detection_matches_legacy_rules(string fileName, string clientId, IncomingBankFileType expected)
        => Assert.Equal(expected, _format.DetectIncomingFileType(fileName, clientId));

    [Fact]
    public void Parses_ack_nack_and_unpaid_files()
    {
        var fileSeq = "000001234520261214000042";
        var ref1 = fileSeq + "0000000001";
        var ref2 = fileSeq + "0000000002";

        var ackHeader = "01" + "0000012345" + fileSeq + new string(' ', 284);
        var ackBody1 = "02" + new string('0', 16) + ref1 + new string(' ', 160) + "ACCEPTED" + new string(' ', 100);
        var ackBody2 = "02" + new string('0', 16) + ref2 + new string(' ', 160) + "REJECTED" + "INVALID BRANCH".PadRight(100);
        var ackTrailer = "03" + new string('0', 78) + "ACCEPTED" + "OK".PadRight(30) + new string(' ', 202);

        var ack = _format.ParseAck(string.Join("\r\n", ackHeader, ackBody1, ackBody2, ackTrailer));
        Assert.Equal(fileSeq, ack.FileSequenceNumber);
        Assert.Equal("ACCEPTED", ack.FileStatus);
        Assert.Equal(2, ack.Transactions.Count);
        Assert.Equal(TransactionStatusCode.Success, ack.Transactions[0].Status);
        Assert.Equal(TransactionStatusCode.Rejected, ack.Transactions[1].Status);
        Assert.Equal("INVALID BRANCH", ack.Transactions[1].Reason);

        var nackTrailer = "03" + new string('0', 78) + "REJECTED" + "DUPLICATE FILE SEQ".PadRight(30) + new string(' ', 202);
        var nack = _format.ParseNack(string.Join("\r\n", ackHeader, nackTrailer));
        Assert.Equal(fileSeq, nack.FileSequenceNumber);
        Assert.Equal("REJECTED", nack.FileStatus);
        Assert.Equal("DUPLICATE FILE SEQ", nack.Reason);

        var unpaidLine1 = BuildUnpaidLine(ref1, "UNPAID  ", "ACCOUNT CLOSED", "12345678901", 123456, "02");
        var unpaidLine2 = BuildUnpaidLine(ref2, "REDIRECT", "ACCOUNT REDIRECTED", "12345678902", 5000, "09");
        var unpaid = _format.ParseUnpaid(string.Join("\r\n", unpaidLine1, unpaidLine2));
        Assert.Equal(2, unpaid.Transactions.Count);
        Assert.False(unpaid.Transactions[0].IsRedirect);
        Assert.Equal(1234.56m, unpaid.Transactions[0].Amount);
        Assert.Equal("02", unpaid.Transactions[0].ReasonCode);
        Assert.Equal("ACCOUNT CLOSED", unpaid.Transactions[0].Reason);
        Assert.True(unpaid.Transactions[1].IsRedirect);
    }

    [Fact]
    public void BusinessCalendar_skips_sundays_and_public_holidays()
    {
        var holidays = new HashSet<DateOnly> { new(2026, 12, 16) }; // Day of Reconciliation (Wednesday)
        Assert.Equal(new DateOnly(2026, 12, 14), BusinessCalendar.NextBusinessDay(new DateOnly(2026, 12, 13), holidays)); // Sunday -> Monday
        Assert.Equal(new DateOnly(2026, 12, 17), BusinessCalendar.NextBusinessDay(new DateOnly(2026, 12, 16), holidays)); // Holiday -> Thursday
    }

    private static string BuildUnpaidLine(string bankFileRef, string status, string reason, string origAcc, long amountCents, string reasonCode)
    {
        var chars = new string(' ', 260).ToCharArray();
        "0002".CopyTo(0, chars, 0, 4);
        bankFileRef.PadRight(34).CopyTo(0, chars, 4, 34);
        status.PadRight(8).CopyTo(0, chars, 78, 8);
        reason.PadRight(100).CopyTo(0, chars, 86, 100);
        origAcc.PadLeft(11, '0').CopyTo(0, chars, 217, 11);
        amountCents.ToString().PadLeft(12, '0').CopyTo(0, chars, 229, 12);
        reasonCode.PadRight(2).CopyTo(0, chars, 250, 2);
        return new string(chars);
    }
}
