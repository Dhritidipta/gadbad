using Gadbad.Coping;
using Gadbad.Run;

namespace Gadbad.Tests;

public class RunOptionsTests
{
    [Fact]
    public void Leaves_everything_after_the_dashes_to_the_command()
    {
        var options = RunOptions.Parse(["--target", "http://localhost:5000", "--scene=deploy", "--scene", "Hotel Wi-Fi", "--env", "API_URL", "--", "dotnet", "test", "--scene", "x"]);

        Assert.Equal(["deploy", "Hotel Wi-Fi"], options.Scenes);
        Assert.Equal(["GADBAD_URL", "API_URL"], options.Variables);
        Assert.Equal(["dotnet", "test", "--scene", "x"], options.Command);
        Assert.Equal(Verdict.Bad, options.FailOn);
    }

    [Theory]
    [InlineData("--scene deploy -- npm test", "--target")]
    [InlineData("--target http://localhost -- npm test", "--scene or --rules")]
    [InlineData("--target http://localhost --scene deploy", "after --")]
    [InlineData("--target http://localhost --scene -- npm test", "--scene needs a value")]
    [InlineData("--target http://localhost --scene deploy npm test", "no option npm")]
    [InlineData("--target http://localhost --scene deploy --fail-on sometimes -- npm test", "bad, shaky or never")]
    [InlineData("--target http://localhost --scene deploy --proxy-port x -- npm test", "not a port")]
    public void Says_what_is_missing(string line, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() => RunOptions.Parse(line.Split(' ')));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }
}
