using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Messages;
using Rebus.Pipeline;
using Rebus.Retry.Simple;
using Rebus.Tests.Contracts;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// Exercises the OnNack path: a failing handler makes the message visible again immediately (not after the 30 s
    /// peek lock), it is redelivered until max delivery attempts, and then lands in the error queue.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class NackAndRedelivery : FixtureBase
    {
        private const int MaxDeliveryAttempts = 3;

        [Test]
        public async Task FailingMessageIsRedeliveredThenMovedToErrorQueue()
        {
            var queueName = TestConfig.GetName("nack-redelivery");
            var errorQueueName = TestConfig.GetName("nack-redelivery-error");

            var sqs = Using(new SqsTestClient());
            await sqs.CreateEmptyQueue(queueName);
            var errorQueueUrl = await sqs.CreateEmptyQueue(errorQueueName);

            var attempts = 0;
            var deliveryCountHeaders = new ConcurrentQueue<string>();

            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<string>(async _ =>
            {
                Interlocked.Increment(ref attempts);
                deliveryCountHeaders.Enqueue(MessageContext.Current.Headers.TryGetValue(Headers.DeliveryCount, out var count) ? count : null);
                throw new InvalidOperationException("boom");
            });

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Options(o => o.RetryStrategy(errorQueueName: errorQueueName, maxDeliveryAttempts: MaxDeliveryAttempts))
                .Start();

            var stopwatch = Stopwatch.StartNew();

            await activator.Bus.SendLocal("please fail");

            // the peek lock (visibility timeout) is 5 min: if nack did not reset visibility, the 2nd attempt would come far too late
            var dead = await sqs.WaitForMessage(errorQueueUrl, TimeSpan.FromSeconds(25));

            Console.WriteLine($"Message reached the error queue after {stopwatch.Elapsed}, {attempts} attempts, delivery counts: {string.Join(",", deliveryCountHeaders)}");

            Assert.That(attempts, Is.EqualTo(MaxDeliveryAttempts));
            Assert.That(dead.Body, Does.Contain("rbs2-error-details"));
            Assert.That(deliveryCountHeaders, Is.EqualTo(new[] { "1", "2", "3" }));
        }
    }
}
