using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Tests.Contracts;

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// Subscribe/unsubscribe against the real SNS subscription list and SQS queue policy.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class SubscriptionManagement : FixtureBase
    {
        public class SubscriptionManagementEvent
        {
        }

        [Test]
        public async Task UnsubscribeRemovesTheSnsSubscription()
        {
            var queueName = TestConfig.GetName("subscription-unsubscribe");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);
            var queueArn = await GetQueueArn(sqs, queueUrl);

            var bus = StartBus(queueName);

            await bus.Subscribe<SubscriptionManagementEvent>();
            Assert.That(await CountSubscriptions(queueArn), Is.EqualTo(1), "Subscribe should create exactly one subscription");

            // subscribing again must not duplicate it
            await bus.Subscribe<SubscriptionManagementEvent>();
            Assert.That(await CountSubscriptions(queueArn), Is.EqualTo(1), "Subscribing twice should not create a second subscription");

            await bus.Unsubscribe<SubscriptionManagementEvent>();
            Assert.That(await CountSubscriptions(queueArn), Is.EqualTo(0), "Unsubscribe should remove the subscription");
        }

        [Test]
        public async Task SubscribeRestoresAMissingQueuePolicy()
        {
            var queueName = TestConfig.GetName("subscription-policy");
            var sqs = Using(new SqsTestClient());
            var queueUrl = await sqs.CreateEmptyQueue(queueName);

            var bus = StartBus(queueName);

            await bus.Subscribe<SubscriptionManagementEvent>();
            Assert.That(await GetPolicy(sqs, queueUrl), Is.Not.Empty, "Subscribe should set the queue policy");

            // e.g. the queue was recreated: the subscription survives but the policy is gone
            await sqs.Client.SetQueueAttributesAsync(queueUrl, new Dictionary<string, string> { { "Policy", "" } });
            Assert.That(await GetPolicy(sqs, queueUrl), Is.Empty);

            await bus.Subscribe<SubscriptionManagementEvent>();
            Assert.That(await GetPolicy(sqs, queueUrl), Does.Contain("sqs:SendMessage"), "Subscribe should restore the queue policy");

            await bus.Unsubscribe<SubscriptionManagementEvent>();
        }

        private Bus.IBus StartBus(string queueName)
        {
            var activator = Using(new BuiltinHandlerActivator());

            return Configure.With(activator)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Start();
        }

        private static async Task<string> GetQueueArn(SqsTestClient sqs, string queueUrl)
        {
            var response = await sqs.Client.GetQueueAttributesAsync(new GetQueueAttributesRequest(queueUrl, new List<string> { "QueueArn" }));
            return response.Attributes["QueueArn"];
        }

        private static async Task<string> GetPolicy(SqsTestClient sqs, string queueUrl)
        {
            var response = await sqs.Client.GetQueueAttributesAsync(new GetQueueAttributesRequest(queueUrl, new List<string> { "Policy" }));
            return response.Attributes != null && response.Attributes.TryGetValue("Policy", out var policy) ? policy ?? "" : "";
        }

        private static async Task<int> CountSubscriptions(string queueArn)
        {
            using (var sns = new AmazonSimpleNotificationServiceClient(new FailbackAmazonCredentialsFactory().Create(), new AmazonSimpleNotificationServiceConfig { RegionEndpoint = AmazonSqsTransportFactory.ConnectionInfo.RegionEndpoint }))
            {
                var count = 0;
                string nextToken = null;

                do
                {
                    var response = await sns.ListSubscriptionsAsync(new ListSubscriptionsRequest { NextToken = nextToken });
                    count += response.Subscriptions?.Count(s => s.Endpoint == queueArn) ?? 0;
                    nextToken = response.NextToken;
                }
                while (string.IsNullOrEmpty(nextToken) == false);

                return count;
            }
        }
    }
}
