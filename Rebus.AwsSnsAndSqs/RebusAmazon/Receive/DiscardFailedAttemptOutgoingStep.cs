namespace Rebus.AwsSnsAndSqs.RebusAmazon.Receive
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading.Tasks;
    using Pipeline;
    using Retry.Simple;
    using Transport;

    /// <summary>
    /// With second-level retries, Rebus dispatches the IFailed&lt;T&gt; message in the transaction of the failed attempt
    /// and only clears its own outgoing message buffer. This step runs after the retry step and drops the SQS sends and
    /// SNS publishes the failed attempt buffered in this transport, so only what the IFailed&lt;T&gt; handler sends goes out.
    /// </summary>
    [StepDocumentation("Drops the SQS sends and SNS publishes buffered by a failed attempt before a second-level retry is dispatched.")]
    internal sealed class DiscardFailedAttemptOutgoingStep : IIncomingStep
    {
        public async Task Process(IncomingStepContext context, Func<Task> next)
        {
            if (context.Load<bool>(DefaultRetryStep.DispatchAsFailedMessageKey))
            {
                var transactionContext = context.Load<ITransactionContext>();

                Drain<AmazonOutgoingMessage>(transactionContext, AmazonConstaints.OutgoingMessagesItemsKey);
                Drain<Amazon.SimpleNotificationService.Model.PublishRequest>(transactionContext, AmazonConstaints.SnsPendingPublishesKey);
            }

            await next();
        }

        private static void Drain<T>(ITransactionContext transactionContext, string key)
        {
            if (transactionContext != null && transactionContext.Items.TryGetValue(key, out var value) && value is ConcurrentQueue<T> queue)
            {
                while (queue.TryDequeue(out _))
                {
                }

                // also forget the queue: if the failed attempt's commit already ran (and failed), its OnCommit callback is
                // gone, so the IFailed<T> handler's messages need a fresh queue that registers a new OnCommit
                transactionContext.Items.TryRemove(key, out _);
            }
        }
    }
}

namespace Rebus.AwsSnsAndSqs.RebusAmazon.Receive
{
    using System.Collections.Generic;
    using Pipeline;
    using Retry.Simple;

    /// <summary>
    /// Inserts <see cref="DiscardFailedAttemptOutgoingStep" /> right after the retry step. Matches any
    /// <see cref="IRetryStep" />, not only Rebus' default one; without a retry step the pipeline is left as it is.
    /// </summary>
    internal sealed class DiscardFailedAttemptPipeline : IPipeline
    {
        private readonly IPipeline _inner;
        private readonly DiscardFailedAttemptOutgoingStep _step = new DiscardFailedAttemptOutgoingStep();

        public DiscardFailedAttemptPipeline(IPipeline inner)
        {
            _inner = inner;
        }

        public IOutgoingStep[] SendPipeline() => _inner.SendPipeline();

        public IIncomingStep[] ReceivePipeline()
        {
            var steps = new List<IIncomingStep>(_inner.ReceivePipeline());
            var retryStepIndex = steps.FindIndex(s => s is IRetryStep);

            if (retryStepIndex >= 0)
            {
                steps.Insert(retryStepIndex + 1, _step);
            }

            return steps.ToArray();
        }
    }
}
