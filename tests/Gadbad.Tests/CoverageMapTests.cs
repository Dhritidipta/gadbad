using Gadbad.Coping;
using Gadbad.Faults;
using Gadbad.Traffic;

namespace Gadbad.Tests;

public class CoverageMapTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
    private long _id;

    [Theory]
    [InlineData("/orders/104/track", "/orders/*/track")]
    [InlineData("/users/6f9619ff-8b86-d011-b42d-00cf4fc964ff", "/users/*")]
    [InlineData("/files/65a1b2c3d4e5f60718293a4b", "/files/*")]
    [InlineData("/api/v2/menu", "/api/v2/menu")]
    [InlineData("/internationalisation", "/internationalisation")]
    [InlineData("/", "/")]
    public void Finds_the_shape_of_a_path(string path, string expected) => Assert.Equal(expected, PathShape.Of(path));

    [Fact]
    public void Gathers_requests_for_different_things_into_one_endpoint()
    {
        var rows = Draw(At(0, "GET", "/orders/1", 200), At(100, "GET", "/orders/2", 200), At(200, "DELETE", "/orders/2", 204));

        Assert.Equal([("DELETE", "/orders/*", 1), ("GET", "/orders/*", 2)], rows.Select(r => (r.Method, r.Path, r.Requests)));
    }

    [Fact]
    public void Shows_what_was_tried_and_the_worst_that_came_of_it()
    {
        var row = Assert.Single(Draw(
            At(0, "POST", "/orders", 503, FaultKind.Status),
            At(5, "POST", "/orders", 201),
            At(9000, "POST", "/orders", 201, FaultKind.Mangle)));

        Assert.Equal(new CoverageCell(Trouble.Error, 1, Verdict.Bad), Cell(row, Trouble.Error));
        Assert.Equal(new CoverageCell(Trouble.OddData, 1, null), Cell(row, Trouble.OddData));
        Assert.Equal(new CoverageCell(Trouble.LostAnswer, 0, null), Cell(row, Trouble.LostAnswer));
    }

    [Fact]
    public void Leaves_lost_answers_out_for_requests_that_change_nothing() =>
        Assert.DoesNotContain(Assert.Single(Draw(At(0, "GET", "/menu", 200))).Cells, c => c.Trouble == Trouble.LostAnswer);

    /// <summary>A new kind of fault must be given a place on the map.</summary>
    [Fact]
    public void Knows_every_kind_of_fault()
    {
        foreach (var kind in Enum.GetValues<FaultKind>())
        {
            Assert.Contains(Assert.Single(Draw(At(0, "POST", "/orders", 200, kind))).Cells, c => c.Times == 1);
        }
    }

    private static CoverageCell Cell(CoverageRow row, Trouble trouble) => row.Cells.Single(c => c.Trouble == trouble);

    private static IReadOnlyList<CoverageRow> Draw(params Exchange[] traffic) => CoverageMap.Draw(traffic, Start.AddHours(1));

    private Exchange At(double ms, string method, string path, int status, params FaultKind[] faults) => new()
    {
        Id = ++_id,
        StartedAt = Start.AddMilliseconds(ms),
        FinishedMs = 0,
        Method = method,
        Path = path,
        Status = status,
        Outcome = Outcome.Passed,
        Faults = [.. faults.Select(kind => new AppliedFault("a", "Fault", kind))],
    };
}
