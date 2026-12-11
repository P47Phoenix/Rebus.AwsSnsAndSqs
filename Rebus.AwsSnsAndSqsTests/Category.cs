namespace Rebus.AwsSnsAndSqsTests
{
    public static class Category
    {
        /// <summary>Needs SQS/SNS (LocalStack in CI, or real AWS).</summary>
        public const string AmazonSqs = "amazonsqs";

        /// <summary>Tier 1: pure and deterministic, no network, no credentials. Run by the unit-tier step in build.cake.</summary>
        public const string Unit = "Unit";

        /// <summary>Starts a bus or worker threads without AWS (e.g. in-memory transport). Not part of the unit tier.</summary>
        public const string Integration = "Integration";

        /// <summary>Mutates the process environment. Runs only in the isolated unit-tier process; the full run excludes it (Category!=ProcessEnv).</summary>
        public const string ProcessEnv = "ProcessEnv";
    }
}
