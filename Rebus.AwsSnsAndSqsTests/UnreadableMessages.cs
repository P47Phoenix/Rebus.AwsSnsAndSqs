using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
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
    /// SQS messages whose body is not a Rebus envelope go to the error queue on the first receive instead of being
    /// redelivered forever (issue #17).
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class UnreadableMessages : FixtureBase
    {
        private static readonly object[] Bodies =
        {
            new object[] { "plain text", "not json at all" },
            new object[] { "broken json", "{bad" },
            new object[] { "null envelope", "null" },
            new object[] { "envelope with bad base64", "{\"headers\":{\"rbs2-msg-id\":\"x\"},\"body\":\"!!!not base64!!!\"}" },
            new object[] { "sns notification with bad message", "{\"Type\":\"Notification\",\"Message\":\"%%%\"}" },
            new object[] { "envelope with bad time-to-be-received", "{\"headers\":{\"rbs2-msg-id\":\"x\",\"rbs2-time-to-be-received\":\"garbage\"},\"body\":\"aGk=\"}" },
        };

        [TestCaseSource(nameof(Bodies))]
        public async Task UnreadableMessageGoesToTheErrorQueue(string description, string body)
        {
            var suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            var queueName = TestConfig.GetName($"unreadable-{suffix}");
            var errorQueueName = TestConfig.GetName($"unreadable-error-{suffix}");

            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);
            var errorQueueUrl = await sqs.CreateEmptyQueue(errorQueueName);

            await sqs.Client.SendMessageAsync(queueUrl, body);

            var handled = false;
            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<object>(async _ => handled = true);

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Options(o => o.RetryStrategy(errorQueueName: errorQueueName, maxDeliveryAttempts: 5))
                .Start();

            var stopwatch = Stopwatch.StartNew();
            var dead = await sqs.WaitForMessage(errorQueueUrl, TimeSpan.FromSeconds(20));

            Console.WriteLine($"{description}: in the error queue after {stopwatch.Elapsed}");

            // the error queue holds a normal envelope: headers + base64 body
            var envelope = JObject.Parse(dead.Body);
            var headers = envelope["headers"].ToObject<Dictionary<string, string>>();
            var deadBody = Encoding.UTF8.GetString(Convert.FromBase64String(envelope["body"].Value<string>()));

            Assert.That(headers.ContainsKey("sqs-read-error"), Is.True, "the read error should be kept in a header");
            Assert.That(headers.ContainsKey("sqs-message-id"), Is.True);
            Assert.That(headers.ContainsKey(Headers.ErrorDetails), Is.True, "Rebus' error handler should have added its details");
            Assert.That(deadBody, Is.EqualTo(body), "the raw SQS body should be kept");
            Assert.That(handled, Is.False);

            // acked: gone from the input queue, not just invisible. The delete runs when the transaction context
            // completes, just after the error queue send, so poll for it
            var counts = (visible: "?", inFlight: "?");
            var deleteWatch = Stopwatch.StartNew();

            while (deleteWatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                var attributes = await sqs.Client.GetQueueAttributesAsync(queueUrl, new List<string> { "ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible" });
                counts = (attributes.Attributes["ApproximateNumberOfMessages"], attributes.Attributes["ApproximateNumberOfMessagesNotVisible"]);

                if (counts.visible == "0" && counts.inFlight == "0")
                {
                    break;
                }

                await Task.Delay(250);
            }

            Assert.That(counts, Is.EqualTo(("0", "0")), "the input queue should hold no visible and no in-flight messages");
        }

        [Test]
        public async Task ReadableEnvelopeWithoutMessageIdGoesToTheErrorQueue()
        {
            // a valid envelope without headers is readable, so it is not an "unreadable" message: Rebus itself
            // dead-letters it straight away because it has no rbs2-msg-id. Before 8.2 the error queue send then failed
            // (the SQS batch entry ID was the Rebus message ID), so this also covers the positional batch entry IDs
            var suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            var queueName = TestConfig.GetName($"no-id-{suffix}");
            var errorQueueName = TestConfig.GetName($"no-id-error-{suffix}");

            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);
            var errorQueueUrl = await sqs.CreateEmptyQueue(errorQueueName);

            await sqs.Client.SendMessageAsync(queueUrl, "{\"body\":\"aGk=\"}");

            Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Options(o => o.RetryStrategy(errorQueueName: errorQueueName, maxDeliveryAttempts: 5))
                .Start();

            var dead = await sqs.WaitForMessage(errorQueueUrl, TimeSpan.FromSeconds(20));
            var headers = JObject.Parse(dead.Body)["headers"].ToObject<Dictionary<string, string>>();

            Assert.That(headers[Headers.ErrorDetails], Does.Contain(Headers.MessageId));
            Assert.That(headers.ContainsKey("sqs-read-error"), Is.False);
        }
    }
}
