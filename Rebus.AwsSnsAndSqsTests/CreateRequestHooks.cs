using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Tests.Contracts;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// AmazonSnsAndSqsTransportOptions.PrepareCreateQueueRequest / PrepareCreateTopicRequest let callers add attributes to
    /// the queues and topics the transport creates.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class CreateRequestHooks : FixtureBase
    {
        public class HookedEvent
        {
            public string Text { get; set; }
        }

        /// <summary>Unique topic names per test run, so the topic is always new and the hook always runs.</summary>
        private sealed class UniqueTopicFormatter : ITopicFormatter
        {
            private readonly string _prefix = $"hook{Guid.NewGuid():N}".Substring(0, 16);
            private readonly ConventionBasedTopicFormatter _inner = new ConventionBasedTopicFormatter();

            public string FormatTopic(string topic) => $"{_prefix}-{_inner.FormatTopic(topic)}";
        }

        private static AmazonSnsAndSqsTransportOptions HookedOptions(List<string> createdTopics = null, List<string> createdQueues = null)
        {
            // the README example
            return new AmazonSnsAndSqsTransportOptions
            {
                PrepareCreateQueueRequest = request =>
                {
                    request.Attributes ??= new Dictionary<string, string>();
                    request.Attributes["MessageRetentionPeriod"] = "3600";
                    createdQueues?.Add(request.QueueName);
                },
                PrepareCreateTopicRequest = request =>
                {
                    request.Attributes ??= new Dictionary<string, string>();
                    request.Attributes["DisplayName"] = "hooked";
                    createdTopics?.Add(request.Name);
                }
            };
        }

        private static AmazonSQSClient SqsClient() => new AmazonSQSClient(new FailbackAmazonCredentialsFactory().Create(), new AmazonSQSConfig { RegionEndpoint = AmazonSqsTransportFactory.ConnectionInfo.RegionEndpoint });

        private static AmazonSimpleNotificationServiceClient SnsClient() => new AmazonSimpleNotificationServiceClient(new FailbackAmazonCredentialsFactory().Create(), new AmazonSimpleNotificationServiceConfig { RegionEndpoint = AmazonSqsTransportFactory.ConnectionInfo.RegionEndpoint });

        [Test]
        public async Task CreatedQueueGetsTheHookedAttributes()
        {
            var queueName = TestConfig.GetName($"hooked-queue-{Guid.NewGuid():N}".Substring(0, 21));
            var createdQueues = new List<string>();

            Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, amazonSnsAndSqsTransportOptions: HookedOptions(createdQueues: createdQueues)))
                .Start();

            using (var sqs = SqsClient())
            {
                var url = (await sqs.GetQueueUrlAsync(queueName)).QueueUrl;
                var attributes = await sqs.GetQueueAttributesAsync(url, new List<string> { "MessageRetentionPeriod", "VisibilityTimeout" });

                Assert.That(attributes.Attributes["MessageRetentionPeriod"], Is.EqualTo("3600"));
                Assert.That(attributes.Attributes.ContainsKey("VisibilityTimeout"), Is.True, "the transport's own VisibilityTimeout must survive the hook");
            }

            Assert.That(createdQueues, Does.Contain(queueName));
        }

        [Test]
        public async Task CreatedTopicGetsTheHookedAttributes()
        {
            var queueName = TestConfig.GetName($"hooked-topic-{Guid.NewGuid():N}".Substring(0, 21));
            var createdTopics = new List<string>();
            var formatter = new UniqueTopicFormatter();
            var got = new ManualResetEvent(false);

            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<HookedEvent>(async _ => got.Set());

            var bus = Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, amazonSnsAndSqsTransportOptions: HookedOptions(createdTopics), topicFormatter: formatter))
                .Start();

            await bus.Subscribe<HookedEvent>();
            await bus.Publish(new HookedEvent { Text = "hi" });

            Assert.That(got.WaitOne(TimeSpan.FromSeconds(20)), Is.True, "publishing to the hooked topic should still deliver");
            Assert.That(createdTopics, Has.Count.EqualTo(1));
            Assert.That(await TopicDisplayName(createdTopics[0]), Is.EqualTo("hooked"));

            await bus.Unsubscribe<HookedEvent>();
        }

        [Test]
        public async Task OneWayClientUsesTheTopicHook()
        {
            var createdTopics = new List<string>();

            var client = Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqsAsOneWayClient(options: HookedOptions(createdTopics), topicFormatter: new UniqueTopicFormatter()))
                .Start();

            await client.Publish(new HookedEvent { Text = "one-way" });

            Assert.That(createdTopics, Has.Count.EqualTo(1));
            Assert.That(await TopicDisplayName(createdTopics[0]), Is.EqualTo("hooked"));
        }

        private static async Task<string> TopicDisplayName(string topicName)
        {
            using (var sns = SnsClient())
            {
                var topic = await sns.FindTopicAsync(topicName);
                Assert.That(topic, Is.Not.Null, $"topic {topicName} was not created");
                var attributes = await sns.GetTopicAttributesAsync(topic.TopicArn);
                return attributes.Attributes.TryGetValue("DisplayName", out var displayName) ? displayName : null;
            }
        }
    }
}
