using System;
using NUnit.Framework;

namespace Rebus.AwsSnsAndSqsTests.Unit
{
    // TEMPORARY (issue #27 PR-B spike evidence, removed before merge): proves the unit tier's child process has the
    // AWS variables removed, and that a ProcessEnv test runs in the unit tier but not in the full run.
    [TestFixture, Category(Category.Unit), Category(Category.ProcessEnv)]
    public class PrBDiagnosticTests
    {
        [Test]
        public void UnitTierProcessHasNoAwsVariables()
        {
            foreach (var name in new[] { "AWS_ENDPOINT_URL", "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_PROFILE" })
            {
                var value = Environment.GetEnvironmentVariable(name);
                TestContext.Out.WriteLine($"PR-B diagnostic: {name} present={value != null}");
                Assert.That(value, Is.Null, name);
            }
            TestContext.Out.WriteLine($"PR-B diagnostic: AWS_EC2_METADATA_DISABLED={Environment.GetEnvironmentVariable("AWS_EC2_METADATA_DISABLED")}");
            Assert.That(Environment.GetEnvironmentVariable("AWS_EC2_METADATA_DISABLED"), Is.EqualTo("true"));
        }
    }
}
