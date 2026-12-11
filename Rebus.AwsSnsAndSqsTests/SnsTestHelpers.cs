using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Amazon.SimpleNotificationService;
using NUnit.Framework;
using Rebus.AwsSnsAndSqs;

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>Topic helpers shared by the SNS tests.</summary>
    internal static class SnsTestHelpers
    {
        /// <summary>Unique topic names per test run, so subscriptions from earlier runs don't interfere.</summary>
        public sealed class UniqueTopicFormatter : ITopicFormatter
        {
            private readonly ConventionBasedTopicFormatter _inner = new ConventionBasedTopicFormatter();
            private readonly string _prefix = $"t{Guid.NewGuid():N}".Substring(0, 12);

            /// <summary>Every topic name this formatter produced.</summary>
            public ConcurrentDictionary<string, bool> Formatted { get; } = new ConcurrentDictionary<string, bool>();

            public string FormatTopic(string topic)
            {
                var formatted = $"{_prefix}-{_inner.FormatTopic(topic)}";
                Formatted[formatted] = true;
                return formatted;
            }

            /// <summary>The topic name produced for the type, e.g. <c>TopicFor(nameof(MyEvent))</c>.</summary>
            public string TopicFor(string typeName) => Formatted.Keys.Single(name => name.Contains(typeName));
        }

        /// <summary>
        /// Sets an SNS subscription filter policy on the subscription from <paramref name="queueName" /> to
        /// <paramref name="topicName" />. LocalStack applies it at once; on real AWS it can take minutes.
        /// </summary>
        public static async Task SetFilterPolicy(string topicName, string queueName, string filterPolicy)
        {
            var region = AmazonSqsTransportFactory.ConnectionInfo.RegionEndpoint;

            using (var sns = new AmazonSimpleNotificationServiceClient(new FailbackAmazonCredentialsFactory().Create(), new AmazonSimpleNotificationServiceConfig { RegionEndpoint = region }))
            using (var sqs = new SqsTestClient())
            {
                var topic = await sns.FindTopicAsync(topicName);
                Assert.That(topic, Is.Not.Null, $"topic {topicName} does not exist");

                var queueUrl = (await sqs.Client.GetQueueUrlAsync(queueName)).QueueUrl;
                var queueArn = (await sqs.Client.GetQueueAttributesAsync(queueUrl, new List<string> { "QueueArn" })).Attributes["QueueArn"];

                var subscriptions = await sns.ListSubscriptionsByTopicAsync(topic.TopicArn);
                var subscription = subscriptions.Subscriptions?.SingleOrDefault(s => s.Endpoint == queueArn);
                Assert.That(subscription, Is.Not.Null, $"no subscription from {queueName} to {topicName}");

                await sns.SetSubscriptionAttributesAsync(subscription.SubscriptionArn, "FilterPolicy", filterPolicy);
            }
        }
    }
}
