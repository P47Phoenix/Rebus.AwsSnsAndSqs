using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Rebus.AwsSnsAndSqs.RebusAmazon
{
    /// <summary>
    /// Builds the SQS queue policy that lets an SNS topic deliver to the queue. Hand-rolled because AWSSDK v4 dropped
    /// Amazon.Auth.AccessControlPolicy. The statement matches what 6.x/7.0 wrote with the SDK classes: Allow everyone
    /// sqs:SendMessage on the queue, on condition that aws:SourceArn is the topic.
    /// </summary>
    internal static class SqsQueuePolicy
    {
        private const string SendMessageAction = "sqs:SendMessage";

        /// <summary>
        /// Returns the policy JSON with a statement allowing <paramref name="topicArn"/> to send to
        /// <paramref name="queueArn"/> added, or null when <paramref name="existingPolicyJson"/> already allows it.
        /// </summary>
        public static string AddTopicPermission(string existingPolicyJson, string queueArn, string topicArn)
        {
            var policy = string.IsNullOrWhiteSpace(existingPolicyJson)
                ? new JObject { ["Version"] = "2012-10-17" }
                : JObject.Parse(existingPolicyJson);

            var statements = policy["Statement"] switch
            {
                JArray array => array,
                JObject single => new JArray(single),
                _ => new JArray()
            };

            if (statements.OfType<JObject>().Any(statement => AllowsTopic(statement, queueArn, topicArn)))
            {
                return null;
            }

            statements.Add(new JObject
            {
                ["Sid"] = "rebus-sns-" + Guid.NewGuid().ToString("N"),
                ["Effect"] = "Allow",
                ["Principal"] = new JObject { ["AWS"] = "*" },
                ["Action"] = SendMessageAction,
                ["Resource"] = queueArn,
                ["Condition"] = new JObject { ["ArnLike"] = new JObject { ["aws:SourceArn"] = topicArn } }
            });

            policy["Statement"] = statements;

            return policy.ToString(Formatting.None);
        }

        /// <summary>
        /// Tolerant match, so statements written by the AWS SDK policy classes (6.x/7.0, arrays everywhere, ArnLike or
        /// ArnEquals) or by hand are recognized and not duplicated.
        /// </summary>
        internal static bool AllowsTopic(JObject statement, string queueArn, string topicArn)
        {
            if (string.Equals((string)statement["Effect"], "Allow", StringComparison.OrdinalIgnoreCase) == false)
            {
                return false;
            }

            var actions = Values(statement["Action"]);
            if (actions.Any(a => a == "*" || string.Equals(a, "sqs:*", StringComparison.OrdinalIgnoreCase) || string.Equals(a, SendMessageAction, StringComparison.OrdinalIgnoreCase)) == false)
            {
                return false;
            }

            var resources = Values(statement["Resource"]);
            if (resources.Length > 0 && resources.Any(r => r == "*" || r == queueArn) == false)
            {
                return false;
            }

            if (!(statement["Condition"] is JObject conditions))
            {
                return false;
            }

            return conditions.Properties()
                .Select(op => op.Value as JObject)
                .Where(op => op != null)
                .SelectMany(op => op.Properties())
                .Where(key => string.Equals(key.Name, "aws:SourceArn", StringComparison.OrdinalIgnoreCase))
                .Any(key => Values(key.Value).Contains(topicArn));
        }

        private static string[] Values(JToken token)
        {
            switch (token)
            {
                case null:
                    return new string[0];
                case JArray array:
                    return array.Select(t => (string)t).ToArray();
                default:
                    return new[] { (string)token };
            }
        }
    }
}
