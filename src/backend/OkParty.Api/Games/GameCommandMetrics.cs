using Prometheus;

namespace OkParty.Api.Games;

/// <summary>Low-cardinality timings for diagnosing game-command contention and persistence latency.</summary>
public static class GameCommandMetrics
{
    private static readonly double[] Buckets = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    public static readonly Gauge GameOutboxPendingEntries = Metrics.CreateGauge(
        "okparty_game_outbox_pending_entries",
        "Number of unacknowledged Redis Stream game-event entries.");

    public static readonly Histogram RoomLockWaitSeconds = Metrics.CreateHistogram(
        "okparty_room_lock_wait_seconds",
        "Time spent waiting to acquire a distributed room lock.",
        new HistogramConfiguration { Buckets = Buckets });

    public static readonly Histogram PostgresConnectionOpenSeconds = Metrics.CreateHistogram(
        "okparty_postgres_connection_open_seconds",
        "Time spent acquiring a PostgreSQL connection from Npgsql.",
        new HistogramConfiguration { Buckets = Buckets });

    public static readonly Histogram GameCommandTransactionSeconds = Metrics.CreateHistogram(
        "okparty_game_command_transaction_seconds",
        "Time spent in the PostgreSQL game-command transaction, including commit.",
        new HistogramConfiguration { Buckets = Buckets });

    public static readonly Histogram GameCommandProcessingSeconds = Metrics.CreateHistogram(
        "okparty_game_command_processing_seconds",
        "End-to-end server processing time for a submitted game command.",
        new HistogramConfiguration
        {
            LabelNames = ["outcome"],
            Buckets = Buckets
        });
}
