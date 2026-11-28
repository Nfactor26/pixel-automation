using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Scripting.Engine.CSharp;

namespace Pixel.Scripting.Engine.CSharp.Tests;

[TestFixture]
public sealed class ScriptEngineFactoryFixture
{
    [Test]
    public void CreateIsolatedFactoryReturnsFreshDefaults()
    {
        var factory = new ScriptEngineFactory();

        var isolatedFactory = factory.CreateIsolatedFactory();

        Assert.That(isolatedFactory, Is.Not.SameAs(factory));
        Assert.That(isolatedFactory, Is.TypeOf<ScriptEngineFactory>());
    }
}
