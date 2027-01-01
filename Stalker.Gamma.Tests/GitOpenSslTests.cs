using Stalker.Gamma.Services;

namespace Stalker.Gamma.Tests;

public class GitOpenSslTests
{
    [Theory]
    [InlineData("libssl.so.3", true)]
    [InlineData("libssl.so.1.1", true)]
    // e.g. Ubuntu 26.10, which only has OpenSSL 4
    [InlineData("libssl.so.4", false)]
    public void Linux_needs_an_openssl_libgit2_knows(string installed, bool available)
    {
        Assert.Equal(available, GitOpenSsl.IsAvailableOn(true, name => name == installed));
    }

    [Fact]
    public void Other_systems_need_no_openssl()
    {
        Assert.True(GitOpenSsl.IsAvailableOn(false, _ => false));
    }
}
