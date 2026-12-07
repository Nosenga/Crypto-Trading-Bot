using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TradingBot.Data;
using TradingBot.Models;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class SignalMigrationTests
{
    [Fact]
    public async Task Migration_applies_to_existing_database_with_signals()
    {
        await using var db = await MigratedDatabase.CreateAtPriorSchemaAsync();
        var candle = DateTime.UtcNow.AddHours(-1).ToString("O");
        await db.Context.Database.ExecuteSqlRawAsync(
            $"INSERT INTO Signals (Symbol, Type, Price, Confidence, Source, IsExecuted, GeneratedAt, CandleTimestamp) " +
            $"VALUES ('BTCUSDT', 0, 50000, 80, 'RSI (15m)', 0, '{DateTime.UtcNow:O}', '{candle}')");
        var before = Convert.ToInt32(await db.Context.Database
            .SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM Signals")
            .SingleAsync());

        await db.Context.GetService<IMigrator>()
            .MigrateAsync("20261207101600_AddSignalRejectionReason");

        db.Context.ChangeTracker.Clear();
        Assert.Equal(before, await db.Context.Signals.CountAsync());
        Assert.Equal(1, await db.Context.Signals.CountAsync(signal =>
            signal.RejectionReason == null));
    }

    [Fact]
    public async Task Two_signal_types_from_same_source_and_candle_can_both_be_stored()
    {
        await using var db = await MigratedDatabase.CreateLatestAsync();
        var timestamp = DateTime.UtcNow.AddHours(-1);
        db.Context.Signals.AddRange(
            NewSignal(SignalType.Buy, timestamp),
            NewSignal(SignalType.StrongBuy, timestamp));
        await db.Context.SaveChangesAsync();
        Assert.Equal(2, await db.Context.Signals.CountAsync());
    }

    [Fact]
    public async Task Duplicate_signal_of_same_type_is_still_rejected()
    {
        await using var db = await MigratedDatabase.CreateLatestAsync();
        var timestamp = DateTime.UtcNow.AddHours(-1);
        db.Context.Signals.Add(NewSignal(SignalType.Buy, timestamp));
        await db.Context.SaveChangesAsync();
        db.Context.Signals.Add(NewSignal(SignalType.Buy, timestamp));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.Context.SaveChangesAsync());
    }

    private static Signal NewSignal(SignalType type, DateTime timestamp) => new()
    {
        Symbol = "BTCUSDT", Source = "RSI (15m)", Type = type,
        Price = 50_000m, CandleTimestamp = timestamp
    };

    private sealed class MigratedDatabase(SqliteConnection connection, AppDbContext context)
        : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;

        public static async Task<MigratedDatabase> CreateAtPriorSchemaAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var context = NewContext(connection);
            await context.GetService<IMigrator>()
                .MigrateAsync("20261207065015_AddMicroTargetStrategy");
            return new MigratedDatabase(connection, context);
        }

        public static async Task<MigratedDatabase> CreateLatestAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var context = NewContext(connection);
            await context.Database.MigrateAsync();
            return new MigratedDatabase(connection, context);
        }

        private static AppDbContext NewContext(SqliteConnection connection) =>
            new(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
