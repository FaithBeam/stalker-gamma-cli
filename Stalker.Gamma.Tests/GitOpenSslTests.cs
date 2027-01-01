using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

public class GitOpenSslTests
{
    [Theory]
    [InlineData("libssl.so.3", false, true)]
    [InlineData("libssl.so.1.1", false, true)]
    // e.g. Ubuntu 26.10, which only has OpenSSL 4
    [InlineData("libssl.so.4", false, false)]
    [InlineData("libssl.so.4", true, true)]
    [InlineData("libssl.so.5", true, false)]
    public void Linux_needs_an_openssl_libgit2_knows(
        string installed,
        bool knowsOpenSsl4,
        bool available
    )
    {
        Assert.Equal(
            available,
            GitOpenSsl.IsAvailableOn(true, name => name == installed, () => knowsOpenSsl4)
        );
    }

    [Theory]
    [InlineData("\0libssl.so.3\0", false)]
    [InlineData("\0libssl.so.3\0libssl.so.4\0", true)]
    public void Libgit2_that_loads_openssl_4_has_its_name(string contents, bool knows)
    {
        using var dir = new TempDir();
        dir.WriteFile("libgit2-5853918.so", contents);

        Assert.Equal(knows, GitOpenSsl.KnowsOpenSsl4(dir.Path));
    }

    [Fact]
    public void Missing_libgit2_does_not_know_openssl_4()
    {
        using var dir = new TempDir();

        Assert.False(GitOpenSsl.KnowsOpenSsl4(dir.Path));
    }

    [Fact]
    public void Other_systems_need_no_openssl()
    {
        Assert.True(GitOpenSsl.IsAvailableOn(false, _ => false, () => false));
    }
}
