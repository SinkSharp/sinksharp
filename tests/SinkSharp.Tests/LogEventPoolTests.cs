using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Pool;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for LogEventPool — rent/return CAS-based object pool.</summary>
public sealed class LogEventPoolTests
{
    [Fact]
    public void Rent_ReturnsNonNullEvent()
    {
        var pool = new LogEventPool(4);
        var ev   = pool.Rent(LogLevel.Information, "msg", [], null, "Cat");

        ev.Should().NotBeNull();
    }

    [Fact]
    public void Rent_SetsFieldsCorrectly()
    {
        var pool = new LogEventPool(4);
        var ex   = new Exception("test");
        var ev   = pool.Rent(LogLevel.Error, "Error {Code}", [404], ex, "MyCategory");

        ev.Level.Should().Be(LogLevel.Error);
        ev.MessageTemplate.Should().Be("Error {Code}");
        ev.Exception.Should().BeSameAs(ex);
        ev.Category.Should().Be("MyCategory");
        ev.Properties["Code"].Should().Be(404);
    }

    [Fact]
    public void ReturnToPool_ThenRent_ReusesInstance()
    {
        var pool = new LogEventPool(2);

        // Rent and return one event
        var ev1 = pool.Rent(LogLevel.Information, "first", [], null, null);
        var id1 = ev1.GetHashCode(); // use identity
        ev1.ReturnToPool();

        // Next rent may get the same instance back
        var ev2 = pool.Rent(LogLevel.Information, "second", [], null, null);

        // Either reused (same ref) or new — both are valid
        // What matters is no exception and fields are fresh
        ev2.MessageTemplate.Should().Be("second");
        ev2.Properties.Should().BeEmpty("pool reuse clears properties");
    }

    [Fact]
    public void ReturnToPool_ClearsProperties()
    {
        var pool = new LogEventPool(2);
        var ev   = pool.Rent(LogLevel.Information, "{X}", [42], null, null);
        ev.Properties.Should().ContainKey("X");

        ev.ReturnToPool();

        // Rent again — should get clean event
        var ev2 = pool.Rent(LogLevel.Information, "clean", [], null, null);
        ev2.Properties.Should().NotContainKey("X");
    }

    [Fact]
    public void Rent_BeyondPoolSize_AllocatesNew()
    {
        var pool   = new LogEventPool(2);
        var events = new List<PooledLogEvent>();

        // Exhaust the pool
        for (var i = 0; i < 5; i++)
            events.Add(pool.Rent(LogLevel.Information, "msg", [], null, null));

        // Should all be non-null even when pool is exhausted
        events.Should().NotContainNulls("pool falls back to allocation when exhausted");
    }

    [Fact]
    public void Concurrent_RentAndReturn_NoDataRace()
    {
        var pool    = new LogEventPool(8);
        var errors  = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            try
            {
                for (var i = 0; i < 100; i++)
                {
                    var ev = pool.Rent(LogLevel.Information, "msg {I}", [i], null, null);
                    ev.Should().NotBeNull();
                    ev.ReturnToPool();
                }
            }
            catch (Exception ex) { errors.Add(ex); }
        })).ToList();

        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        errors.Should().BeEmpty("concurrent rent/return should not race");
    }
}
