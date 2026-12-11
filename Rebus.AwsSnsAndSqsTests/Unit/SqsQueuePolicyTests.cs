using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Rebus.AwsSnsAndSqs.RebusAmazon;

namespace Rebus.AwsSnsAndSqsTests.Unit
{
    [TestFixture, Category(Category.Unit)]
    public class SqsQueuePolicyTests
    {
        private const string QueueArn = "arn:aws:sqs:us-west-2:123456789012:my-queue";
        private const string TopicArn = "arn:aws:sns:us-west-2:123456789012:my-topic";
        private const string OtherTopicArn = "arn:aws:sns:us-west-2:123456789012:other-topic";

        /// <summary>
        /// Shape written by 6.x/7.0 through Amazon.Auth.AccessControlPolicy (arrays everywhere, ArnLike). Must be
        /// recognized, or every subscribe after upgrading would append a duplicate statement.
        /// </summary>
        private const string SdkWrittenPolicy = "{\"Version\":\"2012-10-17\",\"Id\":\"abc\",\"Statement\":[{\"Sid\":\"1234\",\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"*\"},\"Action\":[\"sqs:SendMessage\"],\"Resource\":[\"" + QueueArn + "\"],\"Condition\":{\"ArnLike\":{\"aws:SourceArn\":[\"" + TopicArn + "\"]}}}]}";

        [TestCase(null)]
        [TestCase("")]
        public void CreatesPolicyWhenNoneExists(string existing)
        {
            var policy = JObject.Parse(SqsQueuePolicy.AddTopicPermission(existing, QueueArn, TopicArn));

            var statement = (JObject)((JArray)policy["Statement"]).Single();
            Assert.That((string)policy["Version"], Is.EqualTo("2012-10-17"));
            Assert.That((string)statement["Effect"], Is.EqualTo("Allow"));
            Assert.That((string)statement["Action"], Is.EqualTo("sqs:SendMessage"));
            Assert.That((string)statement["Resource"], Is.EqualTo(QueueArn));
            Assert.That((string)statement["Condition"]["ArnLike"]["aws:SourceArn"], Is.EqualTo(TopicArn));
        }

        [Test]
        public void RecognizesStatementWrittenByTheSdkPolicyClasses()
        {
            Assert.That(SqsQueuePolicy.AddTopicPermission(SdkWrittenPolicy, QueueArn, TopicArn), Is.Null);
        }

        [Test]
        public void IsIdempotent()
        {
            var once = SqsQueuePolicy.AddTopicPermission(null, QueueArn, TopicArn);

            Assert.That(SqsQueuePolicy.AddTopicPermission(once, QueueArn, TopicArn), Is.Null);
        }

        [Test]
        public void AddsStatementForAnotherTopicAndKeepsExistingOnes()
        {
            var policy = JObject.Parse(SqsQueuePolicy.AddTopicPermission(SdkWrittenPolicy, QueueArn, OtherTopicArn));

            var statements = ((JArray)policy["Statement"]).Cast<JObject>().ToList();
            Assert.That(statements, Has.Count.EqualTo(2));
            Assert.That((string)policy["Id"], Is.EqualTo("abc"), "existing policy fields are preserved");
            Assert.That(statements.Any(s => SqsQueuePolicy.AllowsTopic(s, QueueArn, TopicArn)));
            Assert.That(statements.Any(s => SqsQueuePolicy.AllowsTopic(s, QueueArn, OtherTopicArn)));
        }

        [Test]
        public void HandlesSingleStatementObject()
        {
            var single = "{\"Version\":\"2012-10-17\",\"Statement\":{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"sqs:*\",\"Resource\":\"" + QueueArn + "\",\"Condition\":{\"ArnEquals\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}}";

            Assert.That(SqsQueuePolicy.AddTopicPermission(single, QueueArn, TopicArn), Is.Null);
        }

        [TestCase("{\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"arn:aws:iam::123456789012:root\"},\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + QueueArn + "\",\"Condition\":{\"ArnLike\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}", TestName = "Specific account principal does not let SNS deliver")]
        [TestCase("{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + QueueArn + "\",\"Condition\":{\"ArnNotLike\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}", TestName = "Negated condition operator")]
        [TestCase("{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"sqs:SendMessage\",\"NotResource\":\"" + QueueArn + "\",\"Condition\":{\"ArnLike\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}", TestName = "NotResource")]
        [TestCase("{\"Effect\":\"Allow\",\"Principal\":\"*\",\"NotAction\":\"sqs:DeleteQueue\",\"Resource\":\"" + QueueArn + "\",\"Condition\":{\"ArnLike\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}", TestName = "NotAction")]
        [TestCase("{\"Effect\":\"Allow\",\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + QueueArn + "\",\"Condition\":{\"ArnLike\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}", TestName = "Missing principal")]
        public void DoesNotTreatStatementsThatBlockSnsAsPermission(string statementJson)
        {
            Assert.That(SqsQueuePolicy.AllowsTopic(JObject.Parse(statementJson), QueueArn, TopicArn), Is.False);
        }

        [Test]
        public void AcceptsSnsServicePrincipal()
        {
            var statement = JObject.Parse("{\"Effect\":\"Allow\",\"Principal\":{\"Service\":\"sns.amazonaws.com\"},\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + QueueArn + "\",\"Condition\":{\"ArnEquals\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}");

            Assert.That(SqsQueuePolicy.AllowsTopic(statement, QueueArn, TopicArn), Is.True);
        }

        [Test]
        public void MalformedExistingPolicyThrowsWithContext()
        {
            var exception = Assert.Throws<Rebus.Exceptions.RebusApplicationException>(() => SqsQueuePolicy.AddTopicPermission("{not json", QueueArn, TopicArn));

            Assert.That(exception.Message, Does.Contain(QueueArn));
        }

        [TestCase("Deny", "sqs:SendMessage", QueueArn)]
        [TestCase("Allow", "sqs:ReceiveMessage", QueueArn)]
        [TestCase("Allow", "sqs:SendMessage", "arn:aws:sqs:us-west-2:123456789012:another-queue")]
        public void DoesNotTreatNonMatchingStatementsAsPermission(string effect, string action, string resource)
        {
            var statement = JObject.Parse("{\"Effect\":\"" + effect + "\",\"Principal\":\"*\",\"Action\":\"" + action + "\",\"Resource\":\"" + resource + "\",\"Condition\":{\"ArnLike\":{\"aws:SourceArn\":\"" + TopicArn + "\"}}}");

            Assert.That(SqsQueuePolicy.AllowsTopic(statement, QueueArn, TopicArn), Is.False);
        }
    }
}
