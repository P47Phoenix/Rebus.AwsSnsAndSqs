namespace Rebus.AwsSnsAndSqs.RebusAmazon.Receive
{
    using System;
    using System.Threading.Tasks;
    using Messages;
    using Retry;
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

        public OwnTransactionErrorHandler(IErrorHandler inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public async Task HandlePoisonMessage(TransportMessage transportMessage, ITransactionContext transactionContext, ExceptionInfo exception)
        {
            using (var scope = new RebusTransactionScope())
            {
                await _inner.HandlePoisonMessage(transportMessage, scope.TransactionContext, exception);
                await scope.CompleteAsync();
            }
        }
    }
}
