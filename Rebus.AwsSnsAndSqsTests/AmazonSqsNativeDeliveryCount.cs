using NUnit.Framework;
using Rebus.Tests.Contracts.Transports;

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// SQS' ApproximateReceiveCount is surfaced as the rbs2-delivery-count header
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    internal class AmazonSqsNativeDeliveryCount : NativeDeliveryCount<AmazonSqsTransportFactory>
    {
    }
}
