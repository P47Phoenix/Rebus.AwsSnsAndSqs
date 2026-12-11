using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Messages;
using Rebus.Retry.Simple;
using Rebus.Tests.Contracts;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// Poison messages reach the error queue in every error handler mode, and second-level retries do not send what the
    /// failed attempt buffered.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class ErrorForwarding : FixtureBase
    {
        public class DoWork
        {
            public string Id { get; set; }
        }

        public class WorkDone
        {
            public string Id { get; set; }
        }

        private static string UniqueName(string name) => TestConfig.GetName($"{name}-{Guid.NewGuid():N}".Substring(0, name.Length + 9));

        [Test]
        public async Task NextDeliveryModeMovesAFailingMessageToTheErrorQueue()
        {
            var queueName = UniqueName("nd-fail");
            var errorQueueName = UniqueName("nd-fail-error");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);
            // the error queue is deliberately not created here: the bus must create it at startup (the dead-letter
            // handler is IInitializable, and it is now wrapped in OwnTransactionErrorHandler)

            var attempts = 0;
            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<DoWork>(async _ =>
            {
                Interlocked.Increment(ref attempts);
                throw new InvalidOperationException("always fails");
            });

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Options(o => o.RetryStrategy(errorQueueName: errorQueueName, maxDeliveryAttempts: 2, errorHandlerMode: ErrorHandlerMode.NextDelivery))
                .Start();

            var errorQueueUrl = (await sqs.Client.GetQueueUrlAsync(errorQueueName)).QueueUrl;

            await activator.Bus.SendLocal(new DoWork { Id = "nd" });

            // before the fix the message was deleted without being forwarded, so this timed out
            var dead = await sqs.WaitForMessage(errorQueueUrl, TimeSpan.FromSeconds(30));
            var headers = JObject.Parse(dead.Body)["headers"].ToObject<Dictionary<string, string>>();

            Assert.That(headers.ContainsKey(Headers.ErrorDetails), Is.True);
            Assert.That(attempts, Is.EqualTo(2));
            await AssertQueueEmpty(sqs, queueUrl);
        }

        [Test]
        public async Task NextDeliveryModeMovesAnUnreadableMessageToTheErrorQueue()
        {
            var queueName = UniqueName("nd-bad");
            var errorQueueName = UniqueName("nd-bad-error");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);
            var errorQueueUrl = await sqs.CreateEmptyQueue(errorQueueName);

            await sqs.Client.SendMessageAsync(queueUrl, "not a rebus envelope");

            Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Options(o => o.RetryStrategy(errorQueueName: errorQueueName, maxDeliveryAttempts: 2, errorHandlerMode: ErrorHandlerMode.NextDelivery))
                .Start();

            var dead = await sqs.WaitForMessage(errorQueueUrl, TimeSpan.FromSeconds(30));
            var headers = JObject.Parse(dead.Body)["headers"].ToObject<Dictionary<string, string>>();

            Assert.That(headers.ContainsKey("sqs-read-error"), Is.True);
            await AssertQueueEmpty(sqs, queueUrl);
        }

        [Test]
        public async Task SecondLevelRetryDoesNotSendWhatTheFailedAttemptBuffered()
        {
            var formatter = new SnsTestHelpers.UniqueTopicFormatter();

            // sink for SQS sends
            var sinkQueue = UniqueName("sink");
            var sunk = new ConcurrentQueue<string>();
            var sink = Using(new BuiltinHandlerActivator());
            sink.Handle<string>(async text => sunk.Enqueue(text));
            Configure.With(sink).Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: sinkQueue)).Start();

            // subscriber for SNS publishes
            var events = new ConcurrentQueue<string>();
            var subscriber = Using(new BuiltinHandlerActivator());
            subscriber.Handle<WorkDone>(async evt => events.Enqueue(evt.Id));
            var subscriberBus = Configure.With(subscriber).Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: UniqueName("sub"), topicFormatter: formatter)).Start();
            await subscriberBus.Subscribe<WorkDone>();

            var failedHandled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = Using(new BuiltinHandlerActivator());
            worker.Handle<DoWork>(async (bus, command) =>
            {
                await bus.Advanced.Routing.Send(sinkQueue, "from the failed attempt");
                await bus.Publish(new WorkDone { Id = "from the failed attempt" });
                throw new InvalidOperationException("fails, so IFailed<DoWork> is dispatched");
            });
            worker.Handle<IFailed<DoWork>>(async (bus, failed) =>
            {
                await bus.Advanced.Routing.Send(sinkQueue, "from IFailed");
                await bus.Publish(new WorkDone { Id = "from IFailed" });
                failedHandled.TrySetResult(true);
            });

            Configure.With(worker)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: UniqueName("worker"), topicFormatter: formatter, amazonSnsAndSqsTransportOptions: new AmazonSnsAndSqsTransportOptions { PublishOnCommit = true }))
                .Options(o => o.RetryStrategy(errorQueueName: UniqueName("worker-error"), maxDeliveryAttempts: 1, secondLevelRetriesEnabled: true))
                .Start();

            await worker.Bus.SendLocal(new DoWork { Id = "w" });

            Assert.That(await Task.WhenAny(failedHandled.Task, Task.Delay(TimeSpan.FromSeconds(20))), Is.SameAs(failedHandled.Task), "IFailed<DoWork> was not dispatched");

            var stopwatch = Stopwatch.StartNew();
            while ((sunk.Count < 1 || events.Count < 1) && stopwatch.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(100);
            }

            // give the failed attempt's messages time to arrive, if they were (wrongly) sent
            await Task.Delay(TimeSpan.FromSeconds(5));

            Assert.That(sunk, Is.EqualTo(new[] { "from IFailed" }), "only the IFailed handler's send may go out");
            Assert.That(events, Is.EqualTo(new[] { "from IFailed" }), "only the IFailed handler's publish may go out");
        }

        private static async Task AssertQueueEmpty(SqsTestClient sqs, string queueUrl)
        {
            var counts = (visible: "?", inFlight: "?");
            var stopwatch = Stopwatch.StartNew();

            while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                var attributes = await sqs.Client.GetQueueAttributesAsync(queueUrl, new List<string> { "ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible" });
                counts = (attributes.Attributes["ApproximateNumberOfMessages"], attributes.Attributes["ApproximateNumberOfMessagesNotVisible"]);

                if (counts.visible == "0" && counts.inFlight == "0")
                {
                    return;
                }

                await Task.Delay(250);
            }

            Assert.That(counts, Is.EqualTo(("0", "0")), "the input queue should be empty");
        }
    }
}
