namespace Rebus.AwsSnsAndSqsPerformanceTest
{
    using System;

    internal class SendOptions
    {
        public int MessageSizeKilobytes { get; set; }
        public int MaxDegreeOfParallelism { get; set; }
        public int MaxMessagesPerTask { get; set; }
        public TimeSpan HowLongToSend { get; set; } = TimeSpan.FromMinutes(5);

        // 0 = publish as fast as possible (the original load test). Otherwise publishing pauses while this many
        // messages are published but not yet received, so a slow SNS->SQS delivery (LocalStack) cannot build a
        // backlog that spills into the next scenario.
        public int MaxInFlight { get; set; }

        // How long to keep receiving after publishing stops, waiting for every published message to arrive.
        public TimeSpan DrainTimeout { get; set; } = TimeSpan.Zero;
    }
}