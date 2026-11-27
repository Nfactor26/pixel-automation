using System;
using Microsoft.CodeAnalysis.Scripting;
using NUnit.Framework;
using Pixel.Scripting.Common.CSharp;

namespace Pixel.Scripting.Engine.CSharp.Tests;

[TestFixture]
public sealed class CachedScriptMetadataResolverFixture
{
    [Test]
    public void ReplacingProjectWhitelistRemovesOldEntriesAndAdditiveApiStillAddsEntries()
    {
        var resolver = new CachedScriptMetadataResolver(ScriptMetadataResolver.Default);
        resolver.WithWhiteListedReference("Project.Dependency");
        resolver.WithWhiteListedReference("Legacy.Additive.Caller");

        resolver.ReplaceWhiteListedReferences(Array.Empty<string>());

        Assert.That(resolver.WhiteListedReferences, Is.Empty);
        resolver.WithWhiteListedReference("Legacy.Additive.Caller");
        Assert.That(resolver.WhiteListedReferences, Is.EqualTo(new[] { "Legacy.Additive.Caller" }));
    }

    [Test]
    public void ClearingSavedWhitelistRemovesSeededEntriesAndReopenDoesNotRestoreThem()
    {
        var resolver = new CachedScriptMetadataResolver(ScriptMetadataResolver.Default);
        var savedWhitelist = new[] { "seeded-default" };
        resolver.ReplaceWhiteListedReferences(savedWhitelist);
        Assert.That(resolver.WhiteListedReferences, Is.EqualTo(savedWhitelist));

        savedWhitelist = Array.Empty<string>();
        resolver.ReplaceWhiteListedReferences(savedWhitelist);
        Assert.That(resolver.WhiteListedReferences, Is.Empty);

        // Reopening reads the explicitly empty saved project list rather than reapplying application defaults.
        resolver.ReplaceWhiteListedReferences(savedWhitelist);
        Assert.That(resolver.WhiteListedReferences, Is.Empty);
    }
}
