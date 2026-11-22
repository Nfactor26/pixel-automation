using NUnit.Framework;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using System.Collections.Generic;
using System.Linq;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests
{
    /// <summary>
    /// Test Fixture for <see cref="KnownApplication"/>
    /// </summary>
    [TestFixture]
    public class KnownApplicationFixture
    {
        [Test]
        public void ValidateThatKnownApplicationCanBeCorrectlyInitialized()
        {
            var knownApplication = new KnownApplication("WinApplication", "Windows application",
                "TestAssembly:WinApplication", new List<string>
                {
                    "WINDOWS"
                }
            );
           
            Assert.That(knownApplication.DisplayName, Is.EqualTo("WinApplication"));
            Assert.That(knownApplication.Description, Is.EqualTo("Windows application"));
            Assert.That(knownApplication.TypeKey, Is.EqualTo("TestAssembly:WinApplication"));
            Assert.That(knownApplication.SupportedPlatforms.Any());
        }
    }
}
