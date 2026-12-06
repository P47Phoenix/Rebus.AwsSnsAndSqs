using System;
using System.Collections.Concurrent;
using System.Net;
using System.Collections.Generic;
using Amazon.SQS.Model;
using Rebus.Exceptions;
using Rebus.Transport;

namespace Rebus.AwsSnsAndSqs.RebusAmazon
{
    using Extensions;

    internal class AmazonSQSQueueContext
    {
        private readonly IAmazonInternalSettings m_AmazonInternalSettings;


        private readonly ConcurrentDictionary<string, string> m_concurrentDictionarySqsUris = new ConcurrentDictionary<string, string>();

        private readonly ConcurrentDictionary<string, SqsInfo> m_sqsArnFormUriCache = new ConcurrentDictionary<string, SqsInfo>();

        public AmazonSQSQueueContext(IAmazonInternalSettings m_AmazonInternalSettings)
        {
            this.m_AmazonInternalSettings = m_AmazonInternalSettings;
        }

        public string GetDestinationQueueUrlByName(string address, ITransactionContext transactionContext)
        {
            var url = m_concurrentDictionarySqsUris.GetOrAdd(address.ToLowerInvariant(), key =>
            {
                if (Uri.IsWellFormedUriString(address, UriKind.Absolute))
                {
                    return address;
                }


                var client = m_AmazonInternalSettings.CreateSqsClient(transactionContext);
                var task = client.GetQueueUrlAsync(address);

                AsyncHelpers.RunSync(() => task);

                var urlResponse = task.Result;

                if (urlResponse.HttpStatusCode == HttpStatusCode.OK)
                {
                    return urlResponse.QueueUrl;
                }

                throw new RebusApplicationException($"could not find Url for address: {address} - got errorcode: {urlResponse.HttpStatusCode}");
            });

            return url;
        }

        /// <summary>
        /// Gets the ARN, account, region and name of the queue at <paramref name="sqsUri"/>. The ARN is read from the
        /// queue's QueueArn attribute rather than parsed from the URL, so this works for any endpoint shape
        /// (AWS regional, VPC endpoints, LocalStack's http://localhost:4566/000000000000/queue, ...).
        /// </summary>
        public SqsInfo GetSqsInformationFromUri(string sqsUri, ITransactionContext transactionContext)
        {
            if (m_sqsArnFormUriCache.TryGetValue(sqsUri, out var cached))
            {
                return cached;
            }

            var client = m_AmazonInternalSettings.CreateSqsClient(transactionContext);

            GetQueueAttributesResponse response = null;

            AsyncHelpers.RunSync(async () => response = await client.GetQueueAttributesAsync(sqsUri, new List<string> { "QueueArn" }));

            if (response?.Attributes == null || response.Attributes.TryGetValue("QueueArn", out var queueArn) == false || string.IsNullOrWhiteSpace(queueArn))
            {
                throw new RebusApplicationException($"Could not get the QueueArn attribute of the queue {sqsUri}");
            }

            var sqsInfo = FromArn(sqsUri, queueArn);

            return m_sqsArnFormUriCache.GetOrAdd(sqsUri, sqsInfo);
        }

        /// <summary>Builds an <see cref="SqsInfo"/> from a queue ARN of the form arn:partition:sqs:region:account:name</summary>
        internal static SqsInfo FromArn(string sqsUri, string queueArn)
        {
            var parts = queueArn.Split(new[] { ':' }, 6);

            if (parts.Length != 6)
            {
                throw new RebusApplicationException($"Unexpected SQS queue ARN '{queueArn}' for queue {sqsUri}");
            }

            return new SqsInfo { Url = sqsUri, Arn = queueArn, Region = parts[3], AccountId = parts[4], Name = parts[5] };
        }

        public string GetInputQueueUrl(string Address)
        {
            try
            {
                using (var scope = new RebusTransactionScope())
                {
                    var inputQueueUrl = GetDestinationQueueUrlByName(Address, scope.TransactionContext);

                    return inputQueueUrl;
                }
            }
            catch (Exception exception)
            {
                throw new RebusApplicationException(exception, $"Could not get URL of own input queue '{Address}'");
            }
        }
    }
}
