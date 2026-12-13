using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PayOps.BankFile.Api;
using PayOps.BankFile.Data;
using PayOps.BankFile.Data.Formats;
using PayOps.Database.Entities;
using PayOps.Database.Lookups;
using PayOps.ServiceDefaults;

namespace PayOps.Tests;

[Collection(SqlServerCollection.Name)]
public class BankFileApiTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "payops-bankfile-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly SqlServerFixture _fixture;
    private readonly BankFileApiFactory _factory;

    public BankFileApiTests(SqlServerFixture fixture)
    {
        _fixture = fixture;
        Directory.CreateDirectory(_tempRoot);
        _factory = new BankFileApiFactory(fixture.ConnectionString, _tempRoot);
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private HttpClient Staff(string username, params string[] roles)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', roles));
        client.DefaultRequestHeaders.Add("X-Test-User", username);
        return client;
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task IsolateEligibleQueueAsync()
    {
        await using var db = _fixture.CreatePayOpsContext();
        await db.PaymentSummaries
            .Where(s => s.PaymentBatchId == null && !s.IsOnHold)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsOnHold, true));
        await db.PaymentRejections
            .Where(r => r.PaymentBatchId == null && r.TransactionStatusId == (byte)TransactionStatusCode.Pending)
            .ExecuteUpdateAsync(r => r.SetProperty(x => x.TransactionStatusId, (byte)TransactionStatusCode.PendingUnreconciled));
    }

    private async Task<(Bank Bank, BankClientProfile Profile)> SeedBankProfileAsync(string clientId = "NB", string? profileNumber = null)
    {
        await using var db = _fixture.CreatePayOpsContext();
        var bank = await TestData.AddBankAsync(db);
        var profile = new BankClientProfile
        {
            BankId = bank.Id,
            ClientProfileNumber = profileNumber ?? Random.Shared.Next(10000, 99999).ToString(),
            ClientIdentifier = clientId,
            NominatedAccountNumber = "1100220033",
            ChargesAccountNumber = "1100220044",
            EnvironmentPrefix = "T",
            RunningSequence = 10,
            DailySequence = 0,
            IsActive = true
        };
        db.BankClientProfiles.Add(profile);
        await db.SaveChangesAsync();
        return (bank, profile);
    }

    [Fact]
    public async Task Bank_profiles_enforce_roles_and_support_crud()
    {
        await using var db = _fixture.CreatePayOpsContext();
        var bank = await TestData.AddBankAsync(db);

        var reader = Staff("reader.1", PayOpsRoles.Reader);
        var admin = Staff("admin.1", PayOpsRoles.ClientAdmin);

        var forbidden = await reader.PostAsJsonAsync("/api/bank-profiles", new CreateBankProfileRequest(bank.Id, "99001", "AA", "111", "222", "T"));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var created = await Read<BankProfileDto>(await admin.PostAsJsonAsync("/api/bank-profiles",
            new CreateBankProfileRequest(bank.Id, "99001", "AA", "111000", "222000", "T")));
        Assert.Equal("99001", created.ClientProfileNumber);
        Assert.Equal("111000", created.NominatedAccountNumber);

        var updated = await Read<BankProfileDto>(await admin.PutAsJsonAsync($"/api/bank-profiles/{created.Id}",
            new UpdateBankProfileRequest("99001", "AB", "111999", "222999", "P", true, created.RowVersion)));
        Assert.Equal("AB", updated.ClientIdentifier);
        Assert.Equal("P", updated.EnvironmentPrefix);

        var stale = await admin.PutAsJsonAsync($"/api/bank-profiles/{created.Id}",
            new UpdateBankProfileRequest("99001", "AC", "111999", "222999", "P", true, created.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task End_to_end_draft_maker_checker_outgoing_and_incoming_ack_unpaid_nack()
    {
        await IsolateEligibleQueueAsync();
        var (bank, _) = await SeedBankProfileAsync("NK");
        var dueDate = new DateOnly(2026, 11, 16); // FixedClock is 2026-11-16 SAST

        await using (var db = _fixture.CreatePayOpsContext())
        {
            var normalClient = await TestData.AddClientAsync(db);
            var autoClient = await TestData.AddClientAsync(db);
            autoClient.PrimaryClient.AutoProcess = true;

            // Eligible: due + reconciled
            var s1 = TestData.NewSummary(normalClient.Id, 1);
            s1.PaymentDate = dueDate;
            s1.ReconStatusId = (byte)ReconStatusCode.Reconciled;
            s1.RejectionAccountName = "Client Rejections";
            s1.RejectionBranchCode = "198765";
            s1.RejectionAccountNumber = "9000111222";
            s1.PaymentRecords.Add(TestData.NewRecord(100m));
            s1.PaymentRecords.Add(TestData.NewRecord(250m));

            // Eligible: due + unreconciled BUT AutoProcess = true
            var s2 = TestData.NewSummary(autoClient.Id, 2);
            s2.PaymentDate = dueDate;
            s2.ReconStatusId = (byte)ReconStatusCode.Unreconciled;
            s2.PaymentRecords.Add(TestData.NewRecord(75m));

            // Excluded: on hold
            var held = TestData.NewSummary(normalClient.Id, 3);
            held.PaymentDate = dueDate;
            held.ReconStatusId = (byte)ReconStatusCode.Reconciled;
            held.IsOnHold = true;
            held.PaymentRecords.Add(TestData.NewRecord(50m));

            // Excluded: future dated
            var future = TestData.NewSummary(normalClient.Id, 4);
            future.PaymentDate = dueDate.AddDays(5);
            future.ReconStatusId = (byte)ReconStatusCode.Reconciled;
            future.PaymentRecords.Add(TestData.NewRecord(60m));

            // Excluded: unreconciled and AutoProcess = false
            var unreconciled = TestData.NewSummary(normalClient.Id, 5);
            unreconciled.PaymentDate = dueDate;
            unreconciled.ReconStatusId = (byte)ReconStatusCode.Unreconciled;
            unreconciled.PaymentRecords.Add(TestData.NewRecord(80m));

            db.PaymentSummaries.AddRange(s1, s2, held, future, unreconciled);
            await db.SaveChangesAsync();
        }

        var op = Staff("operator.1", PayOpsRoles.Operator);
        var approverSameAsMaker = Staff("operator.1", PayOpsRoles.Approver);
        var approver = Staff("approver.2", PayOpsRoles.Approver);
        var reader = Staff("reader.1", PayOpsRoles.Reader);

        // 1. Draft run picks up only s1 (2 records) + s2 (1 record) = 3 records, R425.00
        var draft = await Read<BankRunDetail>(await op.PostAsJsonAsync("/api/bank-runs/draft", new CreateDraftRunRequest(bank.Id, "Daily run")));
        Assert.Equal(3, draft.Run.TotalRecords);
        Assert.Equal(425m, draft.Run.TotalValue);
        Assert.Equal(ApprovalStatusCode.Pending, draft.Run.ApprovalStatus);
        Assert.Equal(BatchStatusCode.Created, draft.Run.BatchStatus);

        // 2. Maker cannot approve own run
        var selfApprove = await approverSameAsMaker.PostAsJsonAsync($"/api/bank-runs/{draft.Run.Id}/approve", new ApproveRunRequest(draft.Run.RowVersion, null));
        Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);

        // 3. Reject with empty reason fails; rejecting releases batches so we can re-draft
        var badReject = await approver.PostAsJsonAsync($"/api/bank-runs/{draft.Run.Id}/reject", new RejectRunRequest("   ", draft.Run.RowVersion));
        Assert.Equal(HttpStatusCode.BadRequest, badReject.StatusCode);

        var rejectedRun = await Read<BankRunDetail>(await approver.PostAsJsonAsync($"/api/bank-runs/{draft.Run.Id}/reject",
            new RejectRunRequest("Wrong cutoff", draft.Run.RowVersion)));
        Assert.Equal(ApprovalStatusCode.Rejected, rejectedRun.Run.ApprovalStatus);
        Assert.Equal("Wrong cutoff", rejectedRun.Run.RejectedReason);

        // 4. Re-draft picks up the released batches again
        var draft2 = await Read<BankRunDetail>(await op.PostAsJsonAsync("/api/bank-runs/draft", new CreateDraftRunRequest(bank.Id, "Retry run")));
        Assert.Equal(3, draft2.Run.TotalRecords);

        // 5. Approve by second user + verify stale rowversion conflict
        var approved = await Read<BankRunDetail>(await approver.PostAsJsonAsync($"/api/bank-runs/{draft2.Run.Id}/approve",
            new ApproveRunRequest(draft2.Run.RowVersion, "LGTM")));
        Assert.Equal(ApprovalStatusCode.Approved, approved.Run.ApprovalStatus);

        var conflict = await approver.PostAsJsonAsync($"/api/bank-runs/{draft2.Run.Id}/reject",
            new RejectRunRequest("Too late", draft2.Run.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        // 6. Generate outgoing file -> written to disk, persisted in BankFile, downloadable
        var bankFile = await Read<BankFileSummaryDto>(await op.PostAsync($"/api/bank-runs/{draft2.Run.Id}/generate-file", null));
        Assert.Equal("TNKI001.D0.SQ320", bankFile.FileName);
        Assert.Equal("Written", bankFile.Status);

        var downloadResp = await reader.GetAsync($"/api/bank-files/{bankFile.Id}/download");
        Assert.Equal(HttpStatusCode.OK, downloadResp.StatusCode);
        var fileContent = await downloadResp.Content.ReadAsStringAsync();
        var lines = fileContent.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length); // 1 header + 3 body + 1 trailer
        Assert.All(lines, l => Assert.Equal(320, l.Length));

        var fileSeq = lines[0].Substring(12, 24);
        var ref1 = lines[1].Substring(18, 34);
        var ref2 = lines[2].Substring(18, 34);
        var ref3 = lines[3].Substring(18, 34);

        // 7. Incoming ACK: ref1 ACCEPTED, ref2 REJECTED, ref3 ACCEPTED + duplicate hash check
        var ackContent = string.Join("\r\n",
            "01" + "0000012345" + fileSeq + new string(' ', 284),
            "02" + new string('0', 16) + ref1 + new string(' ', 160) + "ACCEPTED" + new string(' ', 100),
            "02" + new string('0', 16) + ref2 + new string(' ', 160) + "REJECTED" + "CLOSED ACCOUNT".PadRight(100),
            "02" + new string('0', 16) + ref3 + new string(' ', 160) + "ACCEPTED" + new string(' ', 100),
            "03" + new string('0', 78) + "ACCEPTED" + "OK".PadRight(30) + new string(' ', 202));

        var ackResult = await Read<IncomingBankFileResponse>(await op.PostAsJsonAsync("/api/bank-files/incoming",
            new IncomingBankFileRequest("T.NKA001.D0.SQ320", ackContent)));
        Assert.Equal("Processed", ackResult.Outcome);
        Assert.Equal(3, ackResult.RecordsUpdated);

        var dupResult = await Read<IncomingBankFileResponse>(await op.PostAsJsonAsync("/api/bank-files/incoming",
            new IncomingBankFileRequest("T.NKA001.D0.SQ320", ackContent)));
        Assert.Equal("Duplicate", dupResult.Outcome);
        Assert.Equal(0, dupResult.RecordsUpdated);

        // 8. Incoming Unpaid: ref1 UNPAID (creates PendingUnreconciled PaymentRejection), ref3 REDIRECT (skipped)
        var unpaidContent = string.Join("\r\n",
            BuildUnpaidLine(ref1, "UNPAID  ", "INSUFFICIENT FUNDS", "12345678901", 10000, "04"),
            BuildUnpaidLine(ref3, "REDIRECT", "ACCOUNT REDIRECTED", "12345678903", 7500, "09"));

        var unpaidResult = await Read<IncomingBankFileResponse>(await op.PostAsJsonAsync("/api/bank-files/incoming",
            new IncomingBankFileRequest("T.NKO001.D0.SQ320", unpaidContent)));
        Assert.Equal("Processed", unpaidResult.Outcome);
        Assert.Equal(1, unpaidResult.RecordsUpdated);
        Assert.Equal(1, unpaidResult.RejectionsCreated);

        await using (var db = _fixture.CreatePayOpsContext())
        {
            var r1 = await db.PaymentRecords.Include(r => r.PaymentRejection).SingleAsync(r => r.BankFileReference == ref1);
            var r2 = await db.PaymentRecords.SingleAsync(r => r.BankFileReference == ref2);
            var r3 = await db.PaymentRecords.SingleAsync(r => r.BankFileReference == ref3);
            Assert.Equal((byte)TransactionStatusCode.Rejected, r1.TransactionStatusId);
            Assert.NotNull(r1.PaymentRejection);
            Assert.Equal((byte)TransactionStatusCode.PendingUnreconciled, r1.PaymentRejection!.TransactionStatusId);
            Assert.Equal("9000111222", r1.PaymentRejection.AccountNumber);
            Assert.Equal((byte)TransactionStatusCode.Rejected, r2.TransactionStatusId);
            Assert.Equal((byte)TransactionStatusCode.Success, r3.TransactionStatusId); // REDIRECT was skipped!
        }

        // 9. HSOT file is ignored
        var hsotResult = await Read<IncomingBankFileResponse>(await op.PostAsJsonAsync("/api/bank-files/incoming",
            new IncomingBankFileRequest("T.NKA001.HSOT.SQ320", "anything")));
        Assert.Equal("Ignored", hsotResult.Outcome);
    }

    [Fact]
    public async Task JobLease_allows_only_one_owner_until_released()
    {
        using var scope1 = _factory.Services.CreateScope();
        using var scope2 = _factory.Services.CreateScope();
        var lease1 = scope1.ServiceProvider.GetRequiredService<JobLeaseService>();
        var lease2 = scope2.ServiceProvider.GetRequiredService<JobLeaseService>();
        var jobName = TestData.Unique("Job");

        Assert.True(await lease1.TryAcquireAsync(jobName, "worker-A", TimeSpan.FromMinutes(2), CancellationToken.None));
        Assert.False(await lease2.TryAcquireAsync(jobName, "worker-B", TimeSpan.FromMinutes(2), CancellationToken.None));

        await lease1.ReleaseAsync(jobName, "worker-A", CancellationToken.None);
        Assert.True(await lease2.TryAcquireAsync(jobName, "worker-B", TimeSpan.FromMinutes(2), CancellationToken.None));
    }

    [Fact]
    public async Task Incoming_nack_releases_batches_reverts_records_queues_alert_and_archives_file()
    {
        await IsolateEligibleQueueAsync();
        var (bank, _) = await SeedBankProfileAsync("NX");
        var dueDate = new DateOnly(2026, 11, 16);

        await using (var db = _fixture.CreatePayOpsContext())
        {
            var client = await TestData.AddClientAsync(db);
            var s = TestData.NewSummary(client.Id, 1);
            s.PaymentDate = dueDate;
            s.ReconStatusId = (byte)ReconStatusCode.Reconciled;
            s.PaymentRecords.Add(TestData.NewRecord(500m));
            db.PaymentSummaries.Add(s);
            await db.SaveChangesAsync();
        }

        var op = Staff("op.nack", PayOpsRoles.Operator);
        var approver = Staff("app.nack", PayOpsRoles.Approver);
        var reader = Staff("read.nack", PayOpsRoles.Reader);

        var draft = await Read<BankRunDetail>(await op.PostAsJsonAsync("/api/bank-runs/draft", new CreateDraftRunRequest(bank.Id, null)));
        await Read<BankRunDetail>(await approver.PostAsJsonAsync($"/api/bank-runs/{draft.Run.Id}/approve", new ApproveRunRequest(draft.Run.RowVersion, null)));
        var file = await Read<BankFileSummaryDto>(await op.PostAsync($"/api/bank-runs/{draft.Run.Id}/generate-file", null));
        var content = await (await reader.GetAsync($"/api/bank-files/{file.Id}/download")).Content.ReadAsStringAsync();
        var fileSeq = content.Split("\r\n")[0].Substring(12, 24);

        var nackContent = string.Join("\r\n",
            "01" + "0000012345" + fileSeq + new string(' ', 284),
            "03" + new string('0', 78) + "REJECTED" + "INVALID NOMINATED ACCOUNT".PadRight(30) + new string(' ', 202));

        var incomingDir = Path.Combine(_tempRoot, "incoming");
        Directory.CreateDirectory(incomingDir);
        var nackFileName = "T.NXN001.D0.SQ320";
        await File.WriteAllTextAsync(Path.Combine(incomingDir, nackFileName), nackContent);

        using var scope = _factory.Services.CreateScope();
        var incoming = scope.ServiceProvider.GetRequiredService<IncomingBankFileService>();
        var results = await incoming.PollIncomingDirectoryAsync(CancellationToken.None);

        var res = Assert.Single(results);
        Assert.Equal("Nack", res.FileType);
        Assert.Equal("Processed", res.Outcome);
        Assert.Equal(draft.Run.Id, res.PaymentBatchId);
        Assert.Equal(1, res.RecordsUpdated);

        // File was archived with yyyyMMdd suffix
        var archivedPath = Path.Combine(_tempRoot, "archive", nackFileName + "20261116");
        Assert.True(File.Exists(archivedPath));

        await using (var db = _fixture.CreatePayOpsContext())
        {
            var batch = await db.PaymentBatches.SingleAsync(b => b.Id == draft.Run.Id);
            Assert.Equal((byte)BatchStatusCode.Nack, batch.BatchStatusId);
            Assert.Equal("INVALID NOMINATED ACCOUNT", batch.Comment);

            var alert = await db.NotificationMessages.FirstOrDefaultAsync(n => n.Type == NotificationType.OperationsAlert && n.DeduplicationKey.StartsWith($"nack:{draft.Run.Id}:"));
            Assert.NotNull(alert);
        }
    }

    [Fact]
    public async Task Stale_outgoing_watcher_queues_deduplicated_ops_alert()
    {
        var outgoingDir = Path.Combine(_tempRoot, "outgoing");
        Directory.CreateDirectory(outgoingDir);
        var stalePath = Path.Combine(outgoingDir, "TNKI999.D0.SQ320");
        await File.WriteAllTextAsync(stalePath, "stale");
        File.SetLastWriteTimeUtc(stalePath, new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc));

        using var scope = _factory.Services.CreateScope();
        var incoming = scope.ServiceProvider.GetRequiredService<IncomingBankFileService>();

        Assert.Equal(1, await incoming.CheckStaleOutgoingFilesAsync(CancellationToken.None));
        Assert.Equal(0, await incoming.CheckStaleOutgoingFilesAsync(CancellationToken.None)); // Deduplicated!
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

internal sealed class BankFileApiFactory(string connectionString, string tempRoot) : WebApplicationFactory<BankFileApiMarker>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:PayOps", connectionString);
        builder.UseSetting("Authentication:Enabled", "true");
        builder.UseSetting("Authentication:TenantId", "00000000-0000-0000-0000-000000000000");
        builder.UseSetting("Authentication:Audience", "api://payops-bankfile-api");
        builder.UseSetting("BankFile:OutgoingDirectory", Path.Combine(tempRoot, "outgoing"));
        builder.UseSetting("BankFile:IncomingDirectory", Path.Combine(tempRoot, "incoming"));
        builder.UseSetting("BankFile:ArchiveDirectory", Path.Combine(tempRoot, "archive"));
        builder.UseSetting("BankFile:StaleOutgoingMinutes", "30");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(new FixedClock());
            services.AddAuthentication(options =>
                {
                    options.DefaultScheme = TestAuthHandler.SchemeName;
                    options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
        });
    }
}
