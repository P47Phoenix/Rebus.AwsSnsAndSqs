using System.Collections.Generic;
using SqsMessage = Amazon.SQS.Model.Message;
using NUnit.Framework;
using Rebus.AwsSnsAndSqs.RebusAmazon;
using Rebus.AwsSnsAndSqs.RebusAmazon.Receive;
using Rebus.Exceptions;
using Rebus.Messages;

namespace Rebus.AwsSnsAndSqsTests.Unit
{
    /// <summary>Pure unit tests: no AWS or LocalStack needed.</summary>
    [TestFixture, Category(Category.Unit)]
    public class TransportUnitTests
    {
        [TestCase("arn:aws:sqs:us-west-2:123456789012:my-queue", "us-west-2", "123456789012", "my-queue")]
        [TestCase("arn:aws-us-gov:sqs:us-gov-west-1:123456789012:gov-queue", "us-gov-west-1", "123456789012", "gov-queue")]
        [TestCase("arn:aws-cn:sqs:cn-north-1:123456789012:cn-queue.fifo", "cn-north-1", "123456789012", "cn-queue.fifo")]
        public void FromArnParsesQueueArns(string arn, string region, string accountId, string name)
        {
            var info = AmazonSQSQueueContext.FromArn("http://localhost:4566/000000000000/whatever", arn);

            Assert.That(info.Arn, Is.EqualTo(arn));
            Assert.That(info.Region, Is.EqualTo(region));
            Assert.That(info.AccountId, Is.EqualTo(accountId));
            Assert.That(info.Name, Is.EqualTo(name));
            Assert.That(info.Url, Is.EqualTo("http://localhost:4566/000000000000/whatever"));
        }

        [TestCase("not-an-arn")]
        [TestCase("arn:aws:sqs:us-west-2:123456789012")]
        public void FromArnRejectsMalformedArns(string arn)
        {
            Assert.Throws<RebusApplicationException>(() => AmazonSQSQueueContext.FromArn("url", arn));
        }

        [TestCase("3", "3")]
        [TestCase("1", "1")]
        [TestCase("0", null)]
        [TestCase("not-a-number", null)]
        [TestCase(null, null)]
        public void AddNativeDeliveryCountMapsApproximateReceiveCount(string approximateReceiveCount, string expectedHeader)
        {
            var sqsMessage = new SqsMessage { Attributes = new Dictionary<string, string>() };

            if (approximateReceiveCount != null)
            {
                sqsMessage.Attributes["ApproximateReceiveCount"] = approximateReceiveCount;
            }

            var transportMessage = new TransportMessage(new Dictionary<string, string> { { Headers.MessageId, "id" } }, new byte[0]);

            AmazonRecieveMessage.AddNativeDeliveryCount(transportMessage, sqsMessage);

            Assert.That(transportMessage.Headers.TryGetValue(Headers.DeliveryCount, out var header) ? header : null, Is.EqualTo(expectedHeader));
        }

        [Test]
        public void AddNativeDeliveryCountToleratesMissingAttributes()
        {
            var transportMessage = new TransportMessage(new Dictionary<string, string>(), new byte[0]);

            AmazonRecieveMessage.AddNativeDeliveryCount(transportMessage, new SqsMessage { Attributes = null });

            Assert.That(transportMessage.Headers.ContainsKey(Headers.DeliveryCount), Is.False);
        }
    }
}
