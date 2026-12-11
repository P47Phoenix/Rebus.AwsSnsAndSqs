using Rebus.Bus;
using System;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;

namespace Rebus.AwsSnsAndSqs.Config
{
    /// <summary>
    ///     Holds all of the exposed options which can be applied when using the SQS transport.
    /// </summary>
    public class AmazonSnsAndSqsTransportOptions
    {
        /// <summary>
        ///     Default constructor of the exposed SQS transport options.
        /// </summary>
        public AmazonSnsAndSqsTransportOptions()
        {
            ReceiveWaitTimeSeconds = 20;
            UseNativeDeferredMessages = true;
        }

        /// <summary>
        ///     Sets the WaitTimeSeconds on the ReceiveMessage. The default setting is 1, which enables long
        ///     polling for a single second. The number of seconds can be set up to 20 seconds.
        ///     In case no long polling is desired, then set the value to 0.
        /// </summary>
        public int ReceiveWaitTimeSeconds { get; set; }

        /// <summary>
        ///     Configures whether SQS's built-in deferred messages mechanism is to be used when you <see cref="IBus.Defer" />
        ///     messages.
        ///     Defaults to <code>true</code>.
        ///     Please note that SQS's mechanism is only capably of deferring messages up 900 seconds, so you might need to
        ///     set <see cref="UseNativeDeferredMessages" /> to <code>false</code> and then use a "real" timeout manager like e.g.
        ///     one that uses SQL Server to store timeouts.
        /// </summary>
        public bool UseNativeDeferredMessages { get; set; }

        /// <summary>
        ///     Called with the request before the transport creates an SQS queue (the input queue, the error queue, or one created through ITransport.CreateQueue), so you
        ///     can add attributes or tags such as <c>KmsMasterKeyId</c> or <c>MessageRetentionPeriod</c>. Add to <see cref="CreateQueueRequest.Attributes" /> rather than replacing it.
        ///     <c>VisibilityTimeout</c> is already set. Only runs when the queue does not exist yet; existing queues are not
        ///     changed. Use <see cref="CreateQueueRequest.QueueName" /> to tell queues apart.
        /// </summary>
        public Action<CreateQueueRequest> PrepareCreateQueueRequest { get; set; }

        /// <summary>
        ///     Called with the request before the transport creates an SNS topic, so you can add attributes or tags such as
        ///     <c>KmsMasterKeyId</c> or <c>DisplayName</c>. With AWS SDK v4 <see cref="CreateTopicRequest.Attributes" /> and
        ///     <see cref="CreateTopicRequest.Tags" /> start out null. Only runs when the topic does not exist yet; existing
        ///     topics are not changed. Use <see cref="CreateTopicRequest.Name" /> to tell topics apart.
        /// </summary>
        public Action<CreateTopicRequest> PrepareCreateTopicRequest { get; set; }

        /// <summary>
        ///     When <c>true</c>, SNS publishes made inside a handler are sent when the handler's transaction commits, like
        ///     SQS sends: a handler that publishes and then throws publishes nothing, and its retry publishes again.
        ///     Publishing is still at-least-once: the publishes of one commit are sent one by one, so if one of them (or an
        ///     SQS send in the same commit) fails, the message is retried and events already published go out again. With
        ///     second-level retries, the publishes of the last failed attempt are sent together with the IFailed&lt;T&gt;
        ///     dispatch (SQS sends behave the same way).
        ///     Inside a <c>RebusTransactionScope</c> publishes are sent when the scope completes; with no scope
        ///     <see cref="IBus.Publish" /> publishes before it returns.
        ///     Defaults to <c>false</c>: publishes go out immediately, as in all earlier versions, so a handler that
        ///     publishes and then fails publishes once per attempt.
        /// </summary>
        public bool PublishOnCommit { get; set; }
    }
}
