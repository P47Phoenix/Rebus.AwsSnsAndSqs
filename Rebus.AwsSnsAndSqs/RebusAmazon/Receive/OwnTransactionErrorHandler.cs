namespace Rebus.AwsSnsAndSqs.RebusAmazon.Receive
{
    using System;
    using System.Threading.Tasks;
    using Logging;
    using Messages;
    using Retry;
    using Retry.Simple;
    using Transport;

    /// <summary>
    /// Runs the error handler (normally Rebus' dead-letter handler) in its own transaction scope and completes it.
    /// This transport sends SQS messages when a transaction commits, but Rebus acks without committing when it
    /// dead-letters in ErrorHandlerMode.NextDelivery (native delivery count) and for messages without an ID, so a
    /// forward made through the receive transaction would be dropped while the message is deleted.
    /// </summary>
    internal sealed class OwnTransactionErrorHandler : IErrorHandler
    {
        private readonly IErrorHandler _inner;
        private readonly RetryStrategySettings _retryStrategySettings;
        private readonly ILog _log;

        public OwnTransactionErrorHandler(IErrorHandler inner, RetryStrategySettings retryStrategySettings, IRebusLoggerFactory rebusLoggerFactory)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _retryStrategySettings = retryStrategySettings ?? throw new ArgumentNullException(nameof(retryStrategySettings));
            _log = (rebusLoggerFactory ?? throw new ArgumentNullException(nameof(rebusLoggerFactory))).GetLogger<OwnTransactionErrorHandler>();
        }

        public async Task HandlePoisonMessage(TransportMessage transportMessage, ITransactionContext transactionContext, ExceptionInfo exception)
        {
            using (var scope = new RebusTransactionScope())
            {
                await _inner.HandlePoisonMessage(transportMessage, scope.TransactionContext, exception);

                try
                {
                    // in NextDelivery mode the dead-letter handler only buffered the forward: the SQS send happens here,
                    // outside its own cooldown, so pause like Rebus does to avoid a hot redelivery loop
                    await scope.CompleteAsync();
                }
                catch (Exception forwardException)
                {
                    var cooldownTime = TimeSpan.FromSeconds(_retryStrategySettings.ErrorQueueErrorCooldownTimeSeconds);

                    _log.Warn(forwardException, "Could not move message with ID {messageId} to the error queue - will pause {pauseInterval} to avoid thrashing",
                        transportMessage.Headers.TryGetValue(Headers.MessageId, out var messageId) ? messageId : "<unknown>", cooldownTime);

                    await Task.Delay(cooldownTime);
                    throw;
                }
            }
        }
    }
}
