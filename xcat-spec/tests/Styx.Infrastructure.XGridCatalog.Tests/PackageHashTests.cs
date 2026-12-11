using System.Text;
using Styx.Infrastructure.XGridCatalog.Packages;

namespace Styx.Infrastructure.XGridCatalog.Tests;

[TestFixture]
public sealed class PackageHashTests
{
    [Test]
    public void Compute_returns_the_lowercase_sha256_of_the_content()
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("content"));

        string hash = PackageHash.Compute(content);

        // Valeur de référence : printf 'content' | sha256sum
        Assert.That(hash, Is.EqualTo("ed7002b439e9ac845f22357d822bac1444730fbdb6016d3ec9432297b9ec9f73"));
    }

    [Test]
    public void Compute_returns_different_hashes_for_different_contents()
    {
        using var first = new MemoryStream(Encoding.UTF8.GetBytes("version 1"));
        using var second = new MemoryStream(Encoding.UTF8.GetBytes("version 2"));

        Assert.That(PackageHash.Compute(first), Is.Not.EqualTo(PackageHash.Compute(second)));
    }
}
