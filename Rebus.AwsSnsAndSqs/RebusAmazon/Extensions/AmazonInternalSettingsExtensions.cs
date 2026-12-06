using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Amazon.Auth.AccessControlPolicy;
using Amazon.Auth.AccessControlPolicy.ActionIdentifiers;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Rebus.Logging;
using Rebus.Transport;

namespace Rebus.AwsSnsAndSqs.RebusAmazon.Extensions
{
    internal static class AmazonInternalSettingsExtensions
    {
        internal class LoggerSettingsHelper
        {
            private readonly ILog m_logger;

            public LoggerSettingsHelper(IRebusLoggerFactory rebusLoggerFactory)
            {
                m_logger = rebusLoggerFactory.GetLogger<LoggerSettingsHelper>();
            }

            public ILog Logger => m_logger;
        }

        private static LoggerSettingsHelper s_loggerSettingsHelper = null;

        private static ILog GetLogger(this IRebusLoggerFactory rebusLoggerFactory)
        {
            s_loggerSettingsHelper = s_loggerSettingsHelper ?? new LoggerSettingsHelper(rebusLoggerFactory);

            return s_loggerSettingsHelper.Logger;
        }
        private static readonly ConditionalWeakTable<IAmazonInternalSettings, ConcurrentDictionary<string, Lazy<Task<string>>>> s_topicArnCache = new ConditionalWeakTable<IAmazonInternalSettings, ConcurrentDictionary<string, Lazy<Task<string>>>>();

        public static IAmazonSimpleNotificationService CreateSnsClient(this IAmazonSnsSettings amazonSnsSettings, ITransactionContext transactionContext)
        {
            return transactionContext.GetOrAdd(AmazonConstaints.SnsClientContextKey, () =>
            {
                var client = new AmazonSimpleNotificationServiceClient(amazonSnsSettings.AmazonCredentialsFactory.Create(), amazonSnsSettings.AmazonSimpleNotificationServiceConfig);

                transactionContext.OnDisposed((ITransactionContext context) => client.Dispose());

                return client;
            });
        }

        public static IAmazonSQS CreateSqsClient(this IAmazonSqsSettings amazonSqsSettings, ITransactionContext transactionContext)
        {
            return transactionContext.GetOrAdd(AmazonConstaints.SqsClientContextKey, () =>
            {
                var amazonSqsClient = new AmazonSQSClient(amazonSqsSettings.AmazonCredentialsFactory.Create(), amazonSqsSettings.AmazonSqsConfig);
                transactionContext.OnDisposed((ITransactionContext context) => amazonSqsClient.Dispose());
                return amazonSqsClient;
            });
        }

        /// <summary>
        /// Gets (and creates if missing) the ARN of the SNS topic for <paramref name="topic"/>. Lookups are cached per
        /// settings instance; a failed lookup is evicted so the next call retries it. No Rebus transaction scope is
        /// used, so this is safe to call from inside handlers (e.g. during a publish).
        /// </summary>
        public static Task<string> GetTopicArn(this IAmazonInternalSettings amazonInternalSettings, string topic)
        {
            var cache = s_topicArnCache.GetValue(amazonInternalSettings, _ => new ConcurrentDictionary<string, Lazy<Task<string>>>());

            var lazy = cache.GetOrAdd(topic, t => new Lazy<Task<string>>(() => LookupTopicArn(amazonInternalSettings, t), LazyThreadSafetyMode.ExecutionAndPublication));

            return AwaitAndEvictOnFailure(cache, topic, lazy);
        }

        private static async Task<string> AwaitAndEvictOnFailure(ConcurrentDictionary<string, Lazy<Task<string>>> cache, string topic, Lazy<Task<string>> lazy)
        {
            try
            {
                return await lazy.Value.ConfigureAwait(false);
            }
            catch
            {
                ((ICollection<KeyValuePair<string, Lazy<Task<string>>>>)cache).Remove(new KeyValuePair<string, Lazy<Task<string>>>(topic, lazy));
                throw;
            }
        }

        private static async Task<string> LookupTopicArn(IAmazonInternalSettings amazonInternalSettings, string topic)
        {
            var logger = amazonInternalSettings.RebusLoggerFactory.GetLogger();

            using (var snsClient = new AmazonSimpleNotificationServiceClient(amazonInternalSettings.AmazonCredentialsFactory.Create(), amazonInternalSettings.AmazonSimpleNotificationServiceConfig))
            {
                var topicArn = await snsClient.GetTopicArn(amazonInternalSettings, topic).ConfigureAwait(false);

                logger.Debug("Using sns topic {0} => {1}", topic, topicArn);

                return topicArn;
            }
        }

        public static async Task CheckSqsPolicy(this IAmazonInternalSettings amazonInternalSettings, ITransactionContext transactionContext, string destinationQueueUrlByName, SqsInfo sqsInformation, string topicArn)
        {
            var logger = amazonInternalSettings.RebusLoggerFactory.GetLogger();

            var sqsClient = amazonInternalSettings.CreateSqsClient(transactionContext);

            var attributes = await sqsClient.GetAttributesAsync(destinationQueueUrlByName);

            var policyKey = "Policy";

            var statement = new Statement(Statement.StatementEffect.Allow).WithPrincipals(Principal.AllUsers).WithResources(new Resource(sqsInformation.Arn)).WithConditions(ConditionFactory.NewSourceArnCondition(topicArn)).WithActionIdentifiers(SQSActionIdentifiers.SendMessage);

            Policy sqsPolicy;

            var setPolicy = false;

            if (attributes.ContainsKey(policyKey))
            {
                logger.Debug($"Updating existing policy on sqs queue {0} for topic {1}", sqsInformation.Url, topicArn);
                var policyString = attributes[policyKey];

                attributes = new Dictionary<string, string>();

                sqsPolicy = Policy.FromJson(policyString);

                if (sqsPolicy.CheckIfStatementExists(statement) == false)
                {
                    sqsPolicy = sqsPolicy.WithStatements(statement);
                    attributes.Add(policyKey, sqsPolicy.ToJson());
                    setPolicy = true;
                }
            }
            else
            {
                logger.Debug($"Creating policy on sqs queue {0} for topic {1}", sqsInformation.Url, topicArn);
                attributes = new Dictionary<string, string>();
                sqsPolicy = new Policy().WithStatements(statement);
                attributes.Add(policyKey, sqsPolicy.ToJson());
                setPolicy = true;
            }

            if (setPolicy)
            {
                await sqsClient.SetAttributesAsync(sqsInformation.Url, attributes);
            }
        }
    }
}
