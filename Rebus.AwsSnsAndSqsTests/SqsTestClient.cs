using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Amazon.SQS;
using Amazon.SQS.Model;
using Rebus.AwsSnsAndSqs;

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// Raw SQS access for tests that must bypass the transport (e.g. to put or read exact wire payloads).
    /// Honours AWS_ENDPOINT_URL, so it talks to LocalStack when that is set.
    /// </summary>
    internal sealed class SqsTestClient : IDisposable
    {
        private readonly AmazonSQSClient _client = new AmazonSQSClient(new FailbackAmazonCredentialsFactory().Create(), new AmazonSQSConfig { RegionEndpoint = AmazonSqsTransportFactory.ConnectionInfo.RegionEndpoint });

        public IAmazonSQS Client => _client;

        public async Task<string> CreateEmptyQueue(string queueName)
        {
            var url = (await _client.CreateQueueAsync(new CreateQueueRequest(queueName))).QueueUrl;

            // drain instead of PurgeQueue (AWS allows one purge per 60 s); long polling, and stop only after two empty
            // receives in a row, because short polling samples a subset of servers and can return empty too early
            var emptyReceives = 0;

            while (true)
            {
                var response = await _client.ReceiveMessageAsync(new ReceiveMessageRequest(url) { MaxNumberOfMessages = 10, WaitTimeSeconds = 1 });

                if (response.Messages == null || response.Messages.Count == 0)
                {
                    if (++emptyReceives >= 2)
                    {
                        return url;
                    }

                    continue;
                }

                emptyReceives = 0;

                foreach (var message in response.Messages)
                {
                    await _client.DeleteMessageAsync(url, message.ReceiptHandle);
                }
            }
        }

        public async Task<Message> WaitForMessage(string queueUrl, TimeSpan timeout)
        {
            var stopwatch = Stopwatch.StartNew();

            while (stopwatch.Elapsed < timeout)
            {
                var response = await _client.ReceiveMessageAsync(new ReceiveMessageRequest(queueUrl)
                {
                    MaxNumberOfMessages = 1,
                    WaitTimeSeconds = 1,
                    MessageAttributeNames = new List<string> { "All" },
                    MessageSystemAttributeNames = new List<string> { "All" }
                });

                if (response.Messages != null && response.Messages.Count > 0)
                {
                    var message = response.Messages[0];
                    await _client.DeleteMessageAsync(queueUrl, message.ReceiptHandle);
                    return message;
                }
            }

            throw new TimeoutException($"Did not receive a message from {queueUrl} within {timeout}");
        }

        public void Dispose() => _client.Dispose();
    }
}
