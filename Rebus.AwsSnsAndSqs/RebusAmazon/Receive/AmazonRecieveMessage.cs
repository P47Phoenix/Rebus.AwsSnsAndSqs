namespace Rebus.AwsSnsAndSqs.RebusAmazon.Receive
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.SQS;
    using Amazon.SQS.Model;
    using Extensions;
    using Logging;
    using Messages;
    using Rebus.Time;
    using Threading;
    using Transport;
    using Message = Amazon.SQS.Model.Message;

    internal class AmazonRecieveMessage
    {
        private readonly IAmazonInternalSettings m_amazonInternalSettings;
        private readonly IAmazonMessageProcessorFactory _amazonMessageProcessorFactory;
        private readonly AmazonSQSQueueContext m_amazonSqsQueueContext;
        private readonly ILog m_log;
        private readonly IRebusTime _rebusTime;

        public AmazonRecieveMessage(IAmazonInternalSettings amazonInternalSettings, AmazonSQSQueueContext amazonSQSQueueContext, IAmazonMessageProcessorFactory amazonMessageProcessorFactory, IRebusTime rebusTime)
        {
            _amazonMessageProcessorFactory = amazonMessageProcessorFactory;
            m_amazonInternalSettings = amazonInternalSettings ?? throw new ArgumentNullException(nameof(amazonInternalSettings));
            m_amazonSqsQueueContext = amazonSQSQueueContext ?? throw new ArgumentNullException(nameof(amazonSQSQueueContext));
            m_log = m_amazonInternalSettings.RebusLoggerFactory.GetLogger<AmazonRecieveMessage>();
            _rebusTime = rebusTime;
        }

        /// <inheritdoc />
        public async Task<TransportMessage> Receive(ITransactionContext context, string address, CancellationToken cancellationToken)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            if (address == null)
            {
                throw new InvalidOperationException("This Amazon SQS transport does not have an input queue, hence it is not possible to receive anything");
            }

            var queueUrl = m_amazonSqsQueueContext.GetDestinationQueueUrlByName(address, context);

            if (string.IsNullOrWhiteSpace(queueUrl))
            {
                throw new InvalidOperationException("The queue URL is empty - has the transport not been initialized?");
            }

            var client = m_amazonInternalSettings.CreateSqsClient(context);

            var request = new ReceiveMessageRequest(queueUrl)
            {
                MaxNumberOfMessages = 1,
                WaitTimeSeconds = m_amazonInternalSettings.AmazonSnsAndSqsTransportOptions.ReceiveWaitTimeSeconds,
                MessageSystemAttributeNames = new List<string>(new[] { "All" }),
                MessageAttributeNames = new List<string>(new[] { "All" })
            };

            var response = await client.ReceiveMessageAsync(request, cancellationToken);

            if (response.Messages == null || response.Messages.Any() == false)
            {
                return null;
            }

            var sqsMessage = response.Messages.First();

            var renewalTask = CreateRenewalTaskForMessage(sqsMessage, queueUrl, client);

            // set when the message has already been settled inline (e.g. expired and deleted), so the
            // ack/nack callbacks must not touch the (now invalid) receipt handle again
            var settled = false;

            context.OnAck(async _ =>
            {
                renewalTask.Dispose();

                if (settled)
                {
                    return;
                }

                // the work is done at this point, so never pass on the receive cancellation token
                await client.DeleteMessageAsync(new DeleteMessageRequest(queueUrl, sqsMessage.ReceiptHandle), CancellationToken.None);
            });

            context.OnNack(async _ =>
            {
                renewalTask.Dispose();

                if (settled)
                {
                    return;
                }

                // the receive token may already be cancelled (e.g. on shutdown); we still want the message
                // to become visible to other consumers immediately instead of waiting for the visibility timeout
                await client.ChangeMessageVisibilityAsync(queueUrl, sqsMessage.ReceiptHandle, 0, CancellationToken.None);
            });

            TransportMessage transportMessage;
            bool isExpired;

            try
            {
                IAmazonMessageProcessor amazonMessageProcessor = _amazonMessageProcessorFactory.Create(sqsMessage);

                transportMessage = amazonMessageProcessor.ProcessMessage();

                // inside the try: malformed time headers (rbs2-senttime, rbs2-time-to-be-received) throw here too
                isExpired = transportMessage.MessageIsExpired(_rebusTime, sqsMessage);
            }
            catch (Exception exception)
            {
                // the body is not a Rebus envelope (bad JSON, bad base64, bad time headers, ...). Before 8.2 the exception
                // escaped here, so Rebus never saw the message and SQS redelivered it forever. Hand it to Rebus without a
                // message ID instead: Rebus moves such messages straight to the error queue and acks them.
                m_log.Warn(exception, "Could not read SQS message {sqsMessageId} from {queueUrl}; passing it to Rebus without a message ID so that it is moved to the error queue", sqsMessage.MessageId, queueUrl);

                return CreateUnreadableMessage(sqsMessage, exception);
            }

            if (isExpired)
            {
                settled = true;
                // if the message is expired , we don't want to pass on the cancellation token
                await client.DeleteMessageAsync(new DeleteMessageRequest(queueUrl, sqsMessage.ReceiptHandle), CancellationToken.None);
                return null;
            }

            AddNativeDeliveryCount(transportMessage, sqsMessage);

            renewalTask.Start();
            return transportMessage;
        }

        /// <summary>Header on an unreadable message: why the SQS body could not be read.</summary>
        internal const string ReadErrorHeader = "sqs-read-error";

        /// <summary>Header on an unreadable message: the SQS message ID, for tracing.</summary>
        internal const string SqsMessageIdHeader = "sqs-message-id";

        /// <summary>
        /// Wraps an SQS message whose body is not a Rebus envelope. It deliberately has no <see cref="Headers.MessageId" />:
        /// Rebus passes messages without an ID straight to the error handler (no retries) and acks them, so the message
        /// leaves the input queue and ends up in the error queue with its raw body.
        /// </summary>
        internal static TransportMessage CreateUnreadableMessage(Message sqsMessage, Exception exception)
        {
            var headers = new Dictionary<string, string>
            {
                [ReadErrorHeader] = $"{exception.GetType().Name}: {exception.Message}",
                [SqsMessageIdHeader] = sqsMessage.MessageId ?? ""
            };

            return new TransportMessage(headers, System.Text.Encoding.UTF8.GetBytes(sqsMessage.Body ?? ""));
        }

        /// <summary>
        /// Maps SQS' ApproximateReceiveCount system attribute to Rebus' delivery count header, so that Rebus can
        /// use the broker's count instead of tracking failures in memory.
        /// </summary>
        internal static void AddNativeDeliveryCount(TransportMessage transportMessage, Message sqsMessage)
        {
            if (sqsMessage.Attributes == null)
            {
                return;
            }

            if (sqsMessage.Attributes.TryGetValue("ApproximateReceiveCount", out var receiveCount) == false)
            {
                return;
            }

            if (int.TryParse(receiveCount, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var count) && count > 0)
            {
                transportMessage.Headers[Headers.DeliveryCount] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private IAsyncTask CreateRenewalTaskForMessage(Message message, string queueUrl, IAmazonSQS client)
        {
            return m_amazonInternalSettings.AsyncTaskFactory.Create($"RenewPeekLock-{message.MessageId}", async () =>
            {
                m_log.Info("Renewing peek lock for message with ID {messageId}", message.MessageId);

                var request = new ChangeMessageVisibilityRequest(queueUrl, message.ReceiptHandle, (int)m_amazonInternalSettings.AmazonPeekLockDuration.PeekLockDuration.TotalSeconds);

                await client.ChangeMessageVisibilityAsync(request);
            }, intervalSeconds: (int)m_amazonInternalSettings.AmazonPeekLockDuration.PeekLockRenewalInterval.TotalSeconds, prettyInsignificant: true);
        }
    }
}
