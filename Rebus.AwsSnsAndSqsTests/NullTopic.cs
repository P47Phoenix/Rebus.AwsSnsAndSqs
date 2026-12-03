using Rebus.AwsSnsAndSqs;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    [TopicName(null)]
    public class NullTopic
    {
        public string Message { get; set; }
    }
}
