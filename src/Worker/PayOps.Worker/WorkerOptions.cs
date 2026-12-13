namespace PayOps.Worker;

public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    public bool Enabled { get; set; } = true;
    public int LeaseDurationSeconds { get; set; } = 120;
    public int BankRunCreationIntervalSeconds { get; set; } = 300;
    public int OutgoingDispatchIntervalSeconds { get; set; } = 60;
    public int IncomingPollIntervalSeconds { get; set; } = 60;
    public int OutgoingWatcherIntervalSeconds { get; set; } = 300;
    public int NotificationDispatchIntervalSeconds { get; set; } = 30;
}
