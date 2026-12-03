using System;
using System.Net;
using System.Threading.Tasks;
using Amazon.SQS.Model;
using NUnit.Framework;

namespace Rebus.AwsSnsAndSqsTests
{
    [TestFixture]
    public class TestQueueGeneration
    {
        [Test]
        public async Task Run()
        {
            using (var sqs = new SqsTestClient())
            {
                // unique per run so parallel CI runs / accounts never collide; deleted afterwards
                var queueName = $"rebus-queue-generation-{Guid.NewGuid():N}";
                var response = await sqs.Client.CreateQueueAsync(new CreateQueueRequest(queueName));

                try
                {
                    Assert.That(response.HttpStatusCode, Is.EqualTo(HttpStatusCode.OK), $"Could not create queue '{queueName}'");
                }
                finally
                {
                    await sqs.Client.DeleteQueueAsync(response.QueueUrl);
                }
            }
        }
    }
}
