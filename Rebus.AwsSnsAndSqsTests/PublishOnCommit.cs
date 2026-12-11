using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Amazon.SimpleNotificationService.Model;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.AwsSnsAndSqs.RebusAmazon.Send;
using Rebus.Bus;
using Rebus.Config;
using Rebus.Retry.Simple;
using Rebus.Tests.Contracts;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// AmazonSnsAndSqsTransportOptions.PublishOnCommit sends a handler's SNS publishes when its transaction commits
    /// (issue #16); the default keeps publishing immediately.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class PublishOnCommit : FixtureBase
    {
        public class DoWork
        {
            public string Id { get; set; }
        }

        public class WorkDone
        {
            public string Id { get; set; }
            public string Color { get; set; }
        }

        public class Unmapped
        {
            public string Id { get; set; }
        }

        private static string UniqueName(string name) => TestConfig.GetName($"{name}-{Guid.NewGuid():N}".Substring(0, name.Length + 9));

        [TestCase(true, 1, TestName = "PublishOnCommit: a failed attempt publishes nothing")]
        [TestCase(false, 2, TestName = "Default: every attempt publishes")]
        public async Task HandlerThatPublishesThenFailsOnce(bool publishOnCommit, int expectedEvents)
        {
            var formatter = new SnsTestHelpers.UniqueTopicFormatter();
            var events = new ConcurrentQueue<string>();
            var subscriber = StartSubscriber(UniqueName("sub"), formatter, events);
            await subscriber.Subscribe<WorkDone>();

            var workerQueue = UniqueName("worker");
            var attempts = 0;
            var succeeded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var worker = Using(new BuiltinHandlerActivator());
            worker.Handle<DoWork>(async (bus, command) =>
            {
                await bus.Publish(new WorkDone { Id = command.Id });

                if (Interlocked.Increment(ref attempts) == 1)
                {
                    throw new InvalidOperationException("first attempt fails after publishing");
                }

                succeeded.TrySetResult(true);
            });

            Configure.With(worker)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: workerQueue, topicFormatter: formatter, amazonSnsAndSqsTransportOptions: new AmazonSnsAndSqsTransportOptions { PublishOnCommit = publishOnCommit }))
                .Options(o => o.RetryStrategy(errorQueueName: UniqueName("worker-error"), maxDeliveryAttempts: 2))
                .Start();

            await worker.Bus.SendLocal(new DoWork { Id = "w1" });

            Assert.That(await Task.WhenAny(succeeded.Task, Task.Delay(TimeSpan.FromSeconds(20))), Is.SameAs(succeeded.Task), "the second attempt should succeed");

            await WaitUntil(() => events.Count >= expectedEvents, TimeSpan.FromSeconds(20), $"expected {expectedEvents} events");
            // give an unexpected extra event time to arrive
            await Task.Delay(TimeSpan.FromSeconds(3));

            Assert.That(attempts, Is.EqualTo(2));
            Assert.That(events.Count, Is.EqualTo(expectedEvents));
        }

        [Test]
        public async Task PublishOutsideAHandlerIsSentBeforePublishReturns()
        {
            var formatter = new SnsTestHelpers.UniqueTopicFormatter();
            var events = new ConcurrentQueue<string>();
            var subscriber = StartSubscriber(UniqueName("sub"), formatter, events);
            await subscriber.Subscribe<WorkDone>();

            var publisher = Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqsAsOneWayClient(topicFormatter: formatter, options: new AmazonSnsAndSqsTransportOptions { PublishOnCommit = true }))
                .Start();

            await publisher.Publish(new WorkDone { Id = "outside" });

            await WaitUntil(() => events.Count >= 1, TimeSpan.FromSeconds(20), "a publish outside a handler should still be delivered");
            Assert.That(events, Is.EqualTo(new[] { "outside" }));
        }

        [Test]
        public async Task BufferedPublishesKeepTheirOwnAttributes()
        {
            var formatter = new SnsTestHelpers.UniqueTopicFormatter();
            var redQueue = UniqueName("red");
            var red = new ConcurrentQueue<string>();

            var redActivator = Using(new BuiltinHandlerActivator());
            redActivator.Handle<WorkDone>(async evt => red.Enqueue(evt.Id));
            redActivator.Handle<Unmapped>(async evt => red.Enqueue(evt.Id));

            var redBus = Configure.With(redActivator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: redQueue, topicFormatter: formatter))
                .Start();

            await redBus.Subscribe<WorkDone>();
            await redBus.Subscribe<Unmapped>();

            await SnsTestHelpers.SetFilterPolicy(formatter.TopicFor(nameof(WorkDone)), redQueue, "{\"color\":[\"red\"]}");
            await SnsTestHelpers.SetFilterPolicy(formatter.TopicFor(nameof(Unmapped)), redQueue, "{\"color\":[\"red\"]}");

            var mapper = new SnsAttributeMapperBuilder();
            mapper.AddMap<WorkDone>((evt, headers) => new Dictionary<string, MessageAttributeValue>
            {
                ["color"] = new MessageAttributeValue { DataType = "String", StringValue = evt.Color }
            });

            var handled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = Using(new BuiltinHandlerActivator());
            worker.Handle<DoWork>(async (bus, _) =>
            {
                // all three are buffered until commit: each must keep the attributes it had when it was published
                await bus.Publish(new WorkDone { Id = "blue", Color = "blue" });
                await bus.Publish(new WorkDone { Id = "red", Color = "red" });
                // no mapper: must not inherit color=red from the publish just before it
                await bus.Publish(new Unmapped { Id = "unmapped" });
                handled.TrySetResult(true);
            });

            Configure.With(worker)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: UniqueName("worker"), topicFormatter: formatter, snsAttributeMapperBuilder: mapper, amazonSnsAndSqsTransportOptions: new AmazonSnsAndSqsTransportOptions { PublishOnCommit = true }))
                .Start();

            await worker.Bus.SendLocal(new DoWork { Id = "w" });

            Assert.That(await Task.WhenAny(handled.Task, Task.Delay(TimeSpan.FromSeconds(20))), Is.SameAs(handled.Task), "the handler did not run");

            await WaitUntil(() => red.Count >= 1, TimeSpan.FromSeconds(20), "the red event should pass the filter");
            // give wrongly routed events time to arrive
            await Task.Delay(TimeSpan.FromSeconds(3));

            Assert.That(red, Is.EqualTo(new[] { "red" }), "only color=red may pass: not the blue event, and not the unmapped one");
        }

        private IBus StartSubscriber(string queueName, SnsTestHelpers.UniqueTopicFormatter formatter, ConcurrentQueue<string> received)
        {
            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<WorkDone>(async evt => received.Enqueue(evt.Id));

            return Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, topicFormatter: formatter))
                .Start();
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
