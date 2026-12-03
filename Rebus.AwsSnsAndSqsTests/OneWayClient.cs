using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Routing.TypeBased;
using Rebus.Tests.Contracts;
using Rebus.Tests.Contracts.Extensions;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    /// <summary>
    /// A one-way client (no input queue) can send to a queue and publish to a topic.
    /// </summary>
    [TestFixture]
    [Category(Category.AmazonSqs)]
    public class OneWayClient : FixtureBase
    {
        public class OneWayCommand
        {
            public string Text { get; set; }
        }

        public class OneWayEvent
        {
            public string Text { get; set; }
        }

        [Test]
        public async Task OneWayClientCanSendAndPublish()
        {
            var queueName = TestConfig.GetName("oneway-receiver");
            var payload = Guid.NewGuid().ToString();

            var gotCommand = new ManualResetEvent(false);
            var gotEvent = new ManualResetEvent(false);

            var receiver = Using(new BuiltinHandlerActivator());
            receiver.Handle<OneWayCommand>(async command =>
            {
                if (command.Text == payload)
                {
                    gotCommand.Set();
                }
            });
            receiver.Handle<OneWayEvent>(async evt =>
            {
                if (evt.Text == payload)
                {
                    gotEvent.Set();
                }
            });

            Configure.With(receiver)
                .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
                .Start();

            await receiver.Bus.Subscribe<OneWayEvent>();

            var client = Configure.With(Using(new BuiltinHandlerActivator()))
                .Transport(t => t.UseAmazonSnsAndSqsAsOneWayClient())
                .Routing(r => r.TypeBased().Map<OneWayCommand>(queueName))
                .Start();

            await client.Send(new OneWayCommand { Text = payload });
            await client.Publish(new OneWayEvent { Text = payload });

            gotCommand.WaitOrDie(TimeSpan.FromSeconds(20), "The one-way client's command was not received");
            gotEvent.WaitOrDie(TimeSpan.FromSeconds(20), "The one-way client's event was not received");

            await receiver.Bus.Unsubscribe<OneWayEvent>();
        }
    }
}
