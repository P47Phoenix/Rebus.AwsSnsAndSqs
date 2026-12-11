namespace Rebus.AwsSnsAndSqs.RebusAmazon.Send
{
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Threading.Tasks;
    using Amazon.SimpleNotificationService.Model;
    using Extensions;
    using Messages;
    using Transport;

    internal class SnsAmazonSendMessageProcessor : IAmazonSendMessageProcessor
    {
        private const string PendingPublishesKey = "sns-pending-publishes";

        private readonly string _destinationAddress;
        private readonly IAmazonInternalSettings _amazonInternalSettings;

        public SnsAmazonSendMessageProcessor(string destinationAddress, IAmazonInternalSettings amazonInternalSettings)
        {
            _destinationAddress = destinationAddress;
            _amazonInternalSettings = amazonInternalSettings;
        }

        public async Task SendAsync(TransportMessage message, ITransactionContext context)
        {
            // build the request now: the mapped SNS attributes live in a transaction context item that the next
            // outgoing message overwrites, so they must be captured per message, not at commit time
            var publishRequest = CreatePublishRequest(message, context);

            if (_amazonInternalSettings.AmazonSnsAndSqsTransportOptions?.PublishOnCommit != true)
            {
                await PublishAsync(publishRequest, context);
                return;
            }

            var pending = context.GetOrAdd(PendingPublishesKey, () =>
            {
                var publishes = new ConcurrentQueue<PublishRequest>();

                context.OnCommit(async ctx =>
                {
                    while (publishes.TryDequeue(out var request))
                    {
                        await PublishAsync(request, ctx);
                    }
                });

                return publishes;
            });

            pending.Enqueue(publishRequest);
        }

        private PublishRequest CreatePublishRequest(TransportMessage message, ITransactionContext context)
        {
            var sqsMessage = new AmazonTransportMessage(message.Headers, StringHelper.GetBody(message.Body));

            var msg = _amazonInternalSettings.MessageSerializer.Serialize(sqsMessage);

            var publishRequest = new PublishRequest(_destinationAddress, msg);

            var messageAttributeValues = context.GetOrNull<IDictionary<string, MessageAttributeValue>>(SnsAttributeMapperOutBoundStep.SnsAttributeKey);

            if (messageAttributeValues != null && messageAttributeValues.Count > 0)
            {
                publishRequest.MessageAttributes = new Dictionary<string, MessageAttributeValue>(messageAttributeValues);
            }

            return publishRequest;
        }

        private async Task PublishAsync(PublishRequest publishRequest, ITransactionContext context)
        {
            var snsClient = _amazonInternalSettings.CreateSnsClient(context);

            var publishResponse = await snsClient.PublishAsync(publishRequest);

            if (publishResponse.HttpStatusCode != HttpStatusCode.OK)
            {
                throw new SnsRebusException($"Error publishing message to topic {_destinationAddress}.", publishResponse.CreateAmazonExceptionFromResponse());
            }
        }
    }
}
