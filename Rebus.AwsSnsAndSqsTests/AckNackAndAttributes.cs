using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Rebus.Extensions;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.AwsSnsAndSqs.RebusAmazon.Send;
using Rebus.Config;
using Rebus.Pipeline;
using Rebus.Tests.Contracts;
using Rebus.Tests.Contracts.Extensions;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// Ack deletes the message, nack on shutdown makes it visible straight away, SNS attribute mapping drives
    /// subscription filter policies, and a message close to the size limit round-trips (issue #15).
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class AckNackAndAttributes : FixtureBase
    {
        public class ColoredEvent
        {
            public string Color { get; set; }
            public string Text { get; set; }
        }

        /// <summary>Unique topic names per test run, so subscriptions from earlier runs don't interfere.</summary>
        private sealed class UniqueTopicFormatter : ITopicFormatter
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
        }

        private static string UniqueName(string name) => TestConfig.GetName($"{name}-{Guid.NewGuid():N}".Substring(0, name.Length + 9));

        [Test]
        public async Task AckDeletesTheMessage()
        {
            var queueName = UniqueName("ack");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);

            var handled = Using(new ManualResetEvent(false));
            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<string>(async _ => handled.Set());

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Start();

            await activator.Bus.SendLocal("ack me");
            handled.WaitOrDie(TimeSpan.FromSeconds(20), "the message was not handled");

            // the delete runs in OnAck, just after the handler returns
            var stopwatch = Stopwatch.StartNew();
            var counts = (visible: -1, inFlight: -1);

            while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                counts = await QueueCounts(sqs, queueUrl);

                if (counts.visible == 0 && counts.inFlight == 0)
                {
                    break;
                }

                await Task.Delay(250);
            }

            Assert.That(counts, Is.EqualTo((0, 0)), "after ack the queue must hold no visible and no in-flight messages");
        }

        [Test]
        public async Task NackOnShutdownMakesTheMessageVisibleImmediately()
        {
            var queueName = UniqueName("nack-stop");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);

            var started = Using(new ManualResetEvent(false));
            // registered with Using so it is cleaned up if the test fails early; disposing it twice is safe
            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<string>(async _ =>
            {
                started.Set();
                // runs until the bus shuts down and cancels the handler
                await Task.Delay(Timeout.Infinite, MessageContext.Current.GetCancellationToken());
            });

            // one receive at a time: with more parallelism the worker long-polls again while the handler runs, and on
            // LocalStack that abandoned long-poll swallows the message the moment the nack makes it visible
            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Options(o =>
                {
                    o.SetNumberOfWorkers(1);
                    o.SetMaxParallelism(1);
                })
                .Start();

            await activator.Bus.SendLocal("still working");
            started.WaitOrDie(TimeSpan.FromSeconds(20), "the handler did not start");

            activator.Dispose();

            // the peek lock is 5 min: without the nack the message would stay invisible far longer than this
            var stopwatch = Stopwatch.StartNew();
            var message = await sqs.WaitForMessage(queueUrl, TimeSpan.FromSeconds(10));

            Console.WriteLine($"Message visible again {stopwatch.Elapsed} after the bus was disposed");

            Assert.That(message.Body, Does.Contain("headers"));
        }

        [Test]
        public async Task SnsAttributesDriveSubscriptionFilterPolicies()
        {
            var redQueue = UniqueName("red");
            var allQueue = UniqueName("all");
            var formatter = new UniqueTopicFormatter();

            var red = new ConcurrentQueue<string>();
            var all = new ConcurrentQueue<string>();

            var redBus = StartSubscriber(redQueue, formatter, red);
            var allBus = StartSubscriber(allQueue, formatter, all);

            await redBus.Subscribe<ColoredEvent>();
            await allBus.Subscribe<ColoredEvent>();

            var topicName = formatter.Formatted.Keys.Single(name => name.Contains(nameof(ColoredEvent)));
            // LocalStack applies the policy at once; on real AWS a new filter policy can take minutes to take effect
            await SetFilterPolicy(topicName, redQueue, "{\"color\":[\"red\"]}");

            var mapper = new SnsAttributeMapperBuilder();
            mapper.AddMap<ColoredEvent>((evt, headers) => new Dictionary<string, MessageAttributeValue>
            {
                ["color"] = new MessageAttributeValue { DataType = "String", StringValue = evt.Color }
            });

            var publisher = Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqsAsOneWayClient(topicFormatter: formatter, snsAttributeMapperBuilder: mapper))
                .Start();

            await publisher.Publish(new ColoredEvent { Color = "red", Text = "r1" });
            await publisher.Publish(new ColoredEvent { Color = "blue", Text = "b1" });
            await publisher.Publish(new ColoredEvent { Color = "red", Text = "r2" });

            await WaitUntil(() => all.Count >= 3, TimeSpan.FromSeconds(20), "the unfiltered subscriber should get all 3 events");
            // give a wrongly routed blue event time to arrive
            await Task.Delay(TimeSpan.FromSeconds(3));

            Assert.That(all.OrderBy(t => t), Is.EqualTo(new[] { "b1", "r1", "r2" }));
            Assert.That(red.OrderBy(t => t), Is.EqualTo(new[] { "r1", "r2" }), "the filter policy should only pass color=red");
        }

        [Test]
        public async Task LargeMessageJustUnderTheLimitRoundTrips()
        {
            var queueName = UniqueName("large");
            var sqs = Using(new SqsTestClient());
            await sqs.CreateEmptyQueue(queueName);

            // LocalStack 4.4 allows 256 KiB (AWS allows 1 MiB). The envelope base64-encodes the JSON body (x4/3) and adds
            // the headers, so a 190 000 character payload makes a message of roughly 248 KiB, about 8 KB under the limit.
            var payload = new string('x', 190_000);
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<string>(async text => received.TrySetResult(text));

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Start();

            await activator.Bus.SendLocal(payload);

            var completed = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(20)));

            Assert.That(completed, Is.SameAs(received.Task), "the large message was not received");
            Assert.That(received.Task.Result, Is.EqualTo(payload));
        }

        private Rebus.Bus.IBus StartSubscriber(string queueName, ITopicFormatter formatter, ConcurrentQueue<string> received)
        {
            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<ColoredEvent>(async evt => received.Enqueue(evt.Text));

            return Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, topicFormatter: formatter))
                .Start();
        }

        private static async Task<(int visible, int inFlight)> QueueCounts(SqsTestClient sqs, string queueUrl)
        {
            var attributes = await sqs.Client.GetQueueAttributesAsync(queueUrl, new List<string> { "ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible" });

            return (int.Parse(attributes.Attributes["ApproximateNumberOfMessages"]), int.Parse(attributes.Attributes["ApproximateNumberOfMessagesNotVisible"]));
        }

        private static async Task SetFilterPolicy(string topicName, string queueName, string filterPolicy)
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

        private static async Task WaitUntil(Func<bool> condition, TimeSpan timeout, string message)
        {
            var stopwatch = Stopwatch.StartNew();

            while (!condition())
            {
                if (stopwatch.Elapsed > timeout)
                {
                    Assert.Fail(message);
                }

                await Task.Delay(100);
            }
        }
    }
}
