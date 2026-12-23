using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

public class IdFactoryTests
{
    [Fact]
    public void SameInputs_ProduceSameId()
    {
        var a = IdFactory.Compute("Method", "NS.Foo.Bar", "C:\\proj\\Foo.cs", "Bar(): void");
        var b = IdFactory.Compute("Method", "NS.Foo.Bar", "C:\\proj\\Foo.cs", "Bar(): void");
        Assert.Equal(a, b);
    }

    [Fact]
    public void DifferentInputs_ProduceDifferentId()
    {
        var a = IdFactory.Compute("Method", "NS.Foo.Bar", "Foo.cs", "Bar()");
        var b = IdFactory.Compute("Method", "NS.Foo.Bar", "Foo.cs", "Baz()");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void IdFactory_LocationHash_StableForSameLines()
    {
        var loc1 = new SourceLocation("a.cs", 10, 0, 20, 0);
        var loc2 = new SourceLocation("a.cs", 10, 0, 20, 0);
        Assert.Equal(IdFactory.ForLocation(loc1), IdFactory.ForLocation(loc2));
    }
}
