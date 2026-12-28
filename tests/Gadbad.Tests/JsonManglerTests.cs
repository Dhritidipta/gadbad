using System.Text;
using System.Text.Json.Nodes;
using Gadbad.Faults;

namespace Gadbad.Tests;

public class JsonManglerTests
{
    private const string Document = """{"id":7,"name":"roll","tags":["a","b"],"maker":{"rating":4.5}}""";

    [Theory]
    [InlineData(MangleStyle.Nulls)]
    [InlineData(MangleStyle.MissingFields)]
    [InlineData(MangleStyle.EmptyLists)]
    [InlineData(MangleStyle.NumbersAsText)]
    public void Always_changes_something_and_stays_valid(MangleStyle style)
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var mangled = Mangle(Document, style, seed);

            Assert.NotNull(mangled);
            Assert.NotEqual(Document, mangled);
            Assert.NotNull(JsonNode.Parse(mangled));
        }
    }

    [Fact]
    public void Turns_numbers_into_text() =>
        Assert.Equal("""{"id":"7"}""", Mangle("""{"id":7}""", MangleStyle.NumbersAsText, 1));

    [Fact]
    public void Reaches_objects_inside_a_list() =>
        Assert.Equal("""[{"id":null}]""", Mangle("""[{"id":7}]""", MangleStyle.Nulls, 1));

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("3")]
    [InlineData("null")]
    public void Returns_nothing_when_there_is_nothing_to_damage(string text) =>
        Assert.Null(Mangle(text, MangleStyle.Nulls, 1));

    private static string? Mangle(string json, MangleStyle style, int seed) =>
        new JsonMangler(new Random(seed)).Mangle(Encoding.UTF8.GetBytes(json), style) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
}
