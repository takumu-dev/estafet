namespace Estafet.Common.Tests;

public sealed class ProductVersionTests
{
    [Fact]
    public void The_version_is_the_text_of_the_version_file()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "VERSION");
        string expected = File.ReadAllText(path).Trim();

        Assert.Equal(expected, ProductVersion.Current);
    }
}
