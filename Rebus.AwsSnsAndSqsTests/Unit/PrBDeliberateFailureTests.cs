using NUnit.Framework;

namespace Rebus.AwsSnsAndSqsTests.Unit
{
    // TEMPORARY (issue #27 PR-B QA checks (a) and (d)): a failing Unit test must fail the build at the unit-tier
    // step, and test-results-unit/test-results-unit.trx must still be uploaded. Reverted in the next commit.
    [TestFixture, Category(Category.Unit)]
    public class PrBDeliberateFailureTests
    {
        [Test]
        public void DeliberatelyFails() => Assert.Fail("PR-B QA check (a)/(d): deliberate unit-tier failure");
    }
}
