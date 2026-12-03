using Rebus.AwsSnsAndSqs;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    [TopicName("&^76")]
    public class BadTopic
    {
        public string Message { get; set; }
    }
}
