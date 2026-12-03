using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Routing.TypeBased;
using Rebus.Serialization.Json;
using Rebus.Tests.Contracts;
using Rebus.Tests.Contracts.Extensions;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// Mixed fleets: v6 clients (Rebus 6, Newtonsoft with full type info) and v7 clients (Rebus 8) on the same queues.
    /// The transport envelope is unchanged. v7 buses read v6 messages with either serializer; v7 buses that send to
    /// v6 hosts must configure <c>.Serialization(s => s.UseNewtonsoftJson())</c>, because Rebus 6 deserializes with
    /// Newtonsoft and full type information.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class WireCompatibility : FixtureBase
    {
        public class LegacyMessage
        {
            public string Text { get; set; }
        }

        /// <summary>
        /// An SQS message body exactly as Rebus.AwsSnsAndSqs 6.x (AmazonTransportMessageSerializer + base64 body) wrote it
        /// for a Rebus 6 bus using its default Newtonsoft serializer. Hard-coded on purpose: do not regenerate it with the
        /// current code, or the test stops proving anything.
        /// </summary>
        private const string V6Envelope = "{\"headers\":{\"rbs2-msg-id\":\"5d3c2b1a-0000-4000-8000-000000000006\",\"rbs2-msg-type\":\"Rebus.AwsSnsAndSqsTests.WireCompatibility+LegacyMessage, Rebus.AwsSnsAndSqsTests\",\"rbs2-content-type\":\"application/json;charset=utf-8\",\"rbs2-intent\":\"p2p\",\"rbs2-corr-id\":\"5d3c2b1a-0000-4000-8000-000000000006\",\"rbs2-corr-seq\":\"0\",\"rbs2-sender-address\":\"legacy-v6-client\",\"rbs2-senttime\":\"2021-06-01T12:00:00.0000000+00:00\"},\"body\":\"eyIkdHlwZSI6IlJlYnVzLkF3c1Nuc0FuZFNxc1Rlc3RzLldpcmVDb21wYXRpYmlsaXR5K0xlZ2FjeU1lc3NhZ2UsIFJlYnVzLkF3c1Nuc0FuZFNxc1Rlc3RzIiwiVGV4dCI6ImhlbGxvIGZyb20gYSB2NiBjbGllbnQifQ==\"}";

        [TestCase(true)]
        [TestCase(false)]
        public async Task MessageWrittenByV6ClientIsReceived(bool useNewtonsoft)
        {
            var queueName = TestConfig.GetName(useNewtonsoft ? "wirecompat-from-v6-newtonsoft" : "wirecompat-from-v6-stj");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);

            var received = new ManualResetEvent(false);
            string receivedText = null;

            var activator = Using(new BuiltinHandlerActivator());
            activator.Handle<LegacyMessage>(async message =>
            {
                receivedText = message.Text;
                received.Set();
            });

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Serialization(s =>
                {
                    // false: Rebus 8's default System.Text.Json serializer
                    if (useNewtonsoft)
                    {
                        s.UseNewtonsoftJson();
                    }
                })
                .Start();

            await sqs.Client.SendMessageAsync(queueUrl, V6Envelope);

            received.WaitOrDie(TimeSpan.FromSeconds(20), "The v6-shaped message was not handled");
            Assert.That(receivedText, Is.EqualTo("hello from a v6 client"));
        }

        [Test]
        public async Task NewtonsoftConfiguredBusWritesV6Envelope()
        {
            var inputQueueName = TestConfig.GetName("wirecompat-sender");
            var legacyQueueName = TestConfig.GetName("wirecompat-to-v6");
            var sqs = Using(new SqsTestClient());
            var legacyQueueUrl = await sqs.CreateEmptyQueue(legacyQueueName);

            var activator = Using(new BuiltinHandlerActivator());

            Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: inputQueueName))
                .Serialization(s => s.UseNewtonsoftJson())
                .Routing(r => r.TypeBased().Map<LegacyMessage>(legacyQueueName))
                .Start();

            await activator.Bus.Send(new LegacyMessage { Text = "hello v6" });

            var sqsMessage = await sqs.WaitForMessage(legacyQueueUrl, TimeSpan.FromSeconds(20));

            // envelope: exactly { "headers": {...}, "body": "<base64>" } as v6 reads it
            var envelope = JObject.Parse(sqsMessage.Body);
            Assert.That(envelope.Properties().Select(p => p.Name), Is.EquivalentTo(new[] { "headers", "body" }));
            Assert.That(envelope["headers"]["rbs2-msg-type"].Value<string>(), Does.StartWith("Rebus.AwsSnsAndSqsTests.WireCompatibility+LegacyMessage, Rebus.AwsSnsAndSqsTests"));

            // Rebus 6's serializer rejects anything that is not JSON
            Assert.That(envelope["headers"]["rbs2-content-type"].Value<string>(), Does.StartWith("application/json"));

            // body: decode it the way a Rebus 6 bus does by default (Newtonsoft, TypeNameHandling.All)
            var bodyJson = Encoding.UTF8.GetString(Convert.FromBase64String(envelope["body"].Value<string>()));
            var decoded = JsonConvert.DeserializeObject(bodyJson, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.All });
            Assert.That(decoded, Is.InstanceOf<LegacyMessage>());
            Assert.That(((LegacyMessage)decoded).Text, Is.EqualTo("hello v6"));
        }
    }
}
