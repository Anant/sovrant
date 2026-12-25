using Sovrant.Rendering;

namespace Sovrant.Ui.Tests;

public sealed class CodeColorsTests
{
    private const string CSharp = "// Price\npublic decimal Price(int units) => units * 2; // \"end\"";

    [Theory]
    [InlineData("csharp")]
    [InlineData("C#")]
    [InlineData("cs")]
    public void CSharp_Is_Colored_By_Any_Of_Its_Names(string language)
    {
        var pieces = CodeColors.Split(CSharp, language);

        Assert.Equal(CSharp, string.Concat(pieces.Select(p => p.Text)));
        Assert.Contains(pieces, p => p.Kind == CodeKind.Comment && p.Text.StartsWith("// Price", StringComparison.Ordinal));
        Assert.Contains(pieces, p => p.Kind == CodeKind.Keyword && p.Text.Contains("public", StringComparison.Ordinal));
        Assert.Contains(pieces, p => p.Kind == CodeKind.Name && p.Text == "Price");
        Assert.Contains(pieces, p => p.Kind == CodeKind.Number && p.Text == "2");
    }

    [Theory]
    [InlineData("python", "def f(): return 'x'", CodeKind.Text, "'x'")]
    [InlineData("json", "{\"a\": 1}", CodeKind.Name, "\"a\"")]
    [InlineData("bash", "echo hi # note", CodeKind.Comment, "# note")]
    [InlineData("sql", "SELECT id FROM t", CodeKind.Keyword, "SELECT")]
    [InlineData("ts", "const a = 1;", CodeKind.Keyword, "const ")]
    [InlineData("yml", "a: 1", CodeKind.Number, "1")]
    [InlineData("xaml", "<Grid />", CodeKind.Name, "Grid ")]
    [InlineData("powershell", "# note", CodeKind.Comment, "# note")]
    public void Common_Languages_Are_Colored(string language, string code, CodeKind kind, string text) =>
        Assert.Contains(CodeColors.Split(code, language), p => p.Kind == kind && p.Text == text);

    [Theory]
    [InlineData(null)]
    [InlineData("nosuchlanguage")]
    [InlineData("text")]
    public void Other_Code_Is_One_Plain_Piece(string? language) =>
        Assert.Equal([new CodePiece("var a = 1;", CodeKind.Plain)], CodeColors.Split("var a = 1;", language));

    [Fact]
    public void Very_Long_Code_Keeps_Every_Character()
    {
        var longLine = "var a = 1;\n" + new string('x', 5_000) + "\nvar b = 2;";
        var longCode = string.Concat(Enumerable.Repeat("var a = 1;\n", 10_000));

        Assert.Equal(longLine, string.Concat(CodeColors.Split(longLine, "csharp").Select(p => p.Text)));
        Assert.Equal(longCode, Assert.Single(CodeColors.Split(longCode, "csharp")).Text);
    }

    [Fact]
    public async Task Several_Chats_Can_Color_Code_At_Once()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => CodeColors.Split(CSharp, "csharp"), TestContext.Current.CancellationToken)));

        Assert.All(results, r => Assert.Equal(results[0], r));
    }
}
