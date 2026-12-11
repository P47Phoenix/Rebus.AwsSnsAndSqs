[![CodeFactor](https://www.codefactor.io/repository/github/p47phoenix/rebus.awssnsandsqs/badge)](https://www.codefactor.io/repository/github/p47phoenix/rebus.awssnsandsqs)
[![.NET](https://github.com/P47Phoenix/Rebus.AwsSnsAndSqs/actions/workflows/dotnet.yml/badge.svg?branch=master)](https://github.com/P47Phoenix/Rebus.AwsSnsAndSqs/actions/workflows/dotnet.yml)

# Rebus.AwsSnsAndSqs
Implement aws [sns](https://aws.amazon.com/sns/) and [sqs](https://aws.amazon.com/sqs/) provider for [Rebus](https://github.com/rebus-org/Rebus)
This provider is port of the existing sqs provider located [here](https://github.com/rebus-org/Rebus.AmazonSQS) with the some slight refactoring and the addition of sns support.

## Nuget

* Get rebus
```batch
dotnet add package Rebus.AwsSnsAndSqs
```
* Some aws creds. See [this](https://aws.amazon.com/blogs/developer/referencing-credentials-using-profiles/) for how to set that up.
* Create a bus
```csharp
using(var workHandlerActivator = new BuiltinHandlerActivator())
{
    workHandlerActivator.Handle<string>(s =>
    {
        // handle the message
        Console.WriteLine(s);

        return Task.CompletedTask;
    });
    var queueName = Environment.MachineName;
    var worker = Configure
        .With(workHandlerActivator)
        .Logging(configurer => configurer.Console())
        .Transport(t =>
        {
            // set the worker queue name
            t.UseAmazonSnsAndSqs(workerQueueAddress: queueName);
        })
        .Routing(r =>
        {
            // Map the message type to the queue
            r.TypeBased().Map<string>(queueName);
        })
        .Start();

    // subscribe to string topic
    await worker.Subscribe<string>();

    while(true)
    {        
        Console.Write("message:");
        string line = Console.ReadLine();

        // publish to a topic
        await worker.Publish($"topic {line}");

        // send to this bus queue
        await worker.Send($"{queueName}: {line}");
        
        // send to this bus queue
        await worker.Defer(TimeSpan.FromSeconds(30), $"defer {queueName}: {line}");

    }
}
```
* read Contract based pubsub down a page for more


For more information on rebus there are lots of examples in the wild.
* [Just run a bus](https://github.com/rebus-org/Rebus)
* [Running in core](https://github.com/rebus-org/Rebus.ServiceProvider)
* [Ninject](https://github.com/rebus-org/Rebus.Ninject)
* [StructureMap](https://github.com/rebus-org/Rebus.StructureMap)
* [Search for others](https://github.com/rebus-org)
* [The rebus wiki](https://github.com/rebus-org/Rebus/wiki)

## Target frameworks

Package version | Rebus | AWS SDK | Frameworks
--------------- | ----- | ------- | ----------
8.1+            | 8.x   | 4.x     | netstandard2.0, net10.0
8.0             | 8.x   | 4.x     | netstandard2.0, net8.0
7.x             | 8.x   | 3.7     | netstandard2.0, net8.0
6.x             | 6.x   | 3.3     | net452, netstandard2.0

Everything, including attribute based topics, works on every target framework. From 8.1 the framework-specific build targets .NET 10 (.NET 8 is out of support); .NET 8 and .NET Framework 4.6.2+ apps use the netstandard2.0 build.

## Upgrading from 7.x

8.0 moves to the AWS SDK for .NET v4. The transport's own behaviour and wire format are unchanged.

* **AWSSDK 4.x is required**, so every other AWSSDK.* package in your app must move to v4 too. See AWS' [v4 migration guide](https://docs.aws.amazon.com/sdk-for-net/v4/developer-guide/net-dg-v4.html).
* All AWS SDK types in this package's API now come from v4: `AWSCredentials`, `AmazonSQSConfig`, `AmazonSimpleNotificationServiceConfig`, SNS `MessageAttributeValue` (`SnsAttributeMapperBuilder`, `ISnsAttributeMapper`) and the clients/messages exposed by public extensions. Recompile code that implements `IAmazonCredentialsFactory` or maps SNS attributes.
* `FailbackAmazonCredentialsFactory` uses `DefaultAWSCredentialsIdentityResolver`, v4's default credential chain (the replacement for `FallbackCredentialsFactory`). The chain differs slightly at the edges (e.g. app.config `AWSProfileName`, SSO/web identity order); see the AWS migration guide.
* The SQS queue policy for SNS subscriptions is now built without the removed `Amazon.Auth.AccessControlPolicy` classes. It grants the same permission, and statements written by earlier versions are recognised, so they are not duplicated.
* AWSSDK.Core 4.1 depends on System.IO.Hashing 11, which prints a "doesn't support net8.0" NuGet warning in apps that target net8.0. It comes from the AWS SDK, does not affect this transport, and `<SuppressTfmSupportBuildWarnings>true</SuppressTfmSupportBuildWarnings>` silences it.
* The transport does not set `AWSConfigs.InitializeCollections`; that global stays your choice.

## Upgrading from 6.x

7.x and 8.x target Rebus 8 (CI publishes `8.x.<build number>`). Upgrading from 6.x straight to 8.x, apply these notes and the 7.x ones above. Most applications only need to bump the package, but check these:

* **AWSSDK 3.7 (7.x) or 4.x (8.x) is required.** AWSSDK.Core is shared by every AWS package, so any other AWSSDK.* packages in your app (S3, DynamoDB, ...) must move to the same major version.
* **net452 is no longer supported.** Use 6.x on .NET Framework 4.5.x, or move to .NET Framework 4.6.2+ / .NET 8 (both consume the netstandard2.0 build).
* **Rebus 7+ defaults to System.Text.Json.** The transport envelope on SQS/SNS (`{"headers":{...},"body":"<base64>"}`) and the SNS message attributes are unchanged, but the *message body* is written by the bus serializer. 7.x buses read messages from 6.x services with either serializer. 7.x buses that **send or publish to 6.x services** must keep using Newtonsoft, because Rebus 6 deserializes with Newtonsoft and full type information (built into Rebus 8, no extra package):
  ```csharp
  using Rebus.Serialization.Json;

  Configure.With(activator)
      .Transport(t => t.UseAmazonSnsAndSqs(workerQueueAddress: queueName))
      .Serialization(s => s.UseNewtonsoftJson())
      .Start();
  ```
  Once every service is on 7.x you can drop this and use the System.Text.Json default.
* **Delivery count:** SQS' `ApproximateReceiveCount` is exposed as the `rbs2-delivery-count` header, so Rebus' retry counting survives restarts and works across instances.
* **Failed handlers** make the message visible again immediately (Rebus 8 NACK), as in 6.x.
* **`bus.Unsubscribe` now really removes the SNS subscription.** In 6.x it silently did nothing. If several instances share one input queue (competing consumers), they share one subscription: do not call `Unsubscribe` when a single instance shuts down, or every instance stops receiving the event.
* **Messages whose SQS body is not a Rebus envelope** (bad JSON, bad base64, an SNS notification with a bad Message) go to the error queue on the first receive, since 8.2. Their headers are `sqs-read-error` (the reason) and `sqs-message-id`, and the body is the raw SQS body. Before 8.2 they were redelivered indefinitely. Keep an SQS redrive policy (dead-letter queue) on your queues anyway: a raw body bigger than about 3/4 of the error queue's maximum message size does not fit in the error queue once it is base64-encoded, so such a message is still redelivered until the redrive policy moves it.
* **Error queue forwarding works in every error handler mode** in 8.2 releases after 8.2.48. Before, with `ErrorHandlerMode.NextDelivery` (or a custom `IErrorHandler` that sent through the receive transaction), a dead-lettered message could be deleted without reaching the error queue. The transport now runs the error handler in its own transaction, so a custom `IErrorHandler` gets a fresh transaction context (as Rebus' own handler already does in Immediate mode) and its sends go out when it returns.
* **SNS publishes happen immediately** by default, not when the handler's transaction commits (unchanged from 6.x): a handler that publishes and then fails publishes again on each retry. Since 8.2 you can opt in to publishing on commit, see [Publishing when the handler commits](#publishing-when-the-handler-commits).
* `ISubscriptionStorage.GetSubscriberAddresses` returns `IReadOnlyList<string>` and `IErrorHandler.HandlePoisonMessage` takes an `ExceptionInfo`, following Rebus 8. This only matters if you call or implement them yourself.

## Custom endpoints (LocalStack, VPC endpoints, ...)

The AWS SDK reads `AWS_ENDPOINT_URL` (or `AWS_ENDPOINT_URL_SQS` / `AWS_ENDPOINT_URL_SNS`), so setting that environment variable points the transport at another endpoint without code changes. You can also pass your own configs:

```csharp
t.UseAmazonSnsAndSqs(
    amazonSqsConfig: new AmazonSQSConfig { ServiceURL = "http://localhost:4566" },
    amazonSimpleNotificationServiceConfig: new AmazonSimpleNotificationServiceConfig { ServiceURL = "http://localhost:4566" },
    workerQueueAddress: queueName);
```

## Attributes for created queues and topics

The transport creates missing SQS queues and SNS topics. Since 8.1 you can add attributes or tags to those requests, for example for encryption, retention or tags:

```csharp
var options = new AmazonSnsAndSqsTransportOptions
{
    PrepareCreateQueueRequest = request =>
    {
        // VisibilityTimeout is already in Attributes: add to the dictionary, don't replace it
        request.Attributes["KmsMasterKeyId"] = "alias/my-key";
        request.Attributes["MessageRetentionPeriod"] = "1209600";
    },
    PrepareCreateTopicRequest = request =>
    {
        // AWS SDK v4: Attributes and Tags start out null
        if (request.Attributes == null) request.Attributes = new Dictionary<string, string>();
        request.Attributes["KmsMasterKeyId"] = "alias/my-key";
    }
};

t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, amazonSnsAndSqsTransportOptions: options);
// or: t.UseAmazonSnsAndSqsAsOneWayClient(options: options);
```

* The hooks only run when the transport creates the queue or topic. Existing queues and topics are not changed.
* The queue hook runs for the input queue, the error queue and queues created through `ITransport.CreateQueue`. The transport never creates the queues you send to. Check `request.QueueName` or `request.Name` to treat queues or topics differently.
* FIFO queues and topics are not supported by the transport, because it never sets `MessageGroupId`. Don't set `FifoQueue` / `FifoTopic`.
* A queue hook that throws makes the bus fail to start. A topic hook that throws fails the first publish or subscribe for that topic, and the next call retries. Topic hooks can run concurrently for different topics, so keep them thread-safe.


## Publishing when the handler commits

SQS sends from a handler are sent when the handler's transaction commits. By default SNS publishes go out straight away, so a handler that publishes and then throws has already published, and each retry publishes again. Since 8.2 you can make publishes wait for the commit too:

```csharp
t.UseAmazonSnsAndSqs(
    workerQueueAddress: queueName,
    amazonSnsAndSqsTransportOptions: new AmazonSnsAndSqsTransportOptions { PublishOnCommit = true });
```

* A handler that publishes and then throws publishes nothing.
* It is still at-least-once: the publishes of a commit are sent one by one, so if one of them (or an SQS send in the same commit) fails, the message is retried and the events already published are published again.
* With second-level retries, what the failed attempt published (and sent) is dropped; only what the `IFailed<T>` handler publishes or sends goes out.
* Inside a `RebusTransactionScope`, publishes are sent when the scope completes (and dropped if it doesn't). Outside a handler and without a scope, `bus.Publish` publishes before it returns.
* Each publish keeps the SNS attributes it was mapped with, even though it is sent later.
* It is off by default because it changes when subscribers see events. It may become the default in a future major version.

## Contract based pubsub

For example this following contract
```csharp
using System;

namespace Topic.Contracts
{
    public class MessengerMessage
    {
        public string Message { get; set; }

        public DateTime CreateDateTime { get; set; }
        public string Sender { get; set; }
    }
}
```

Will create a topic like
```
Topic_Contracts_MessengerMessage--Topic_Contracts
```

In this example of pub sub the client and the worker is the same.
Each instance will create queue using the machine name and pid of the process.
```csharp
var queueName = $"{Environment.MachineName}_{Process.GetCurrentProcess().Id}".ToLowerInvariant();
```
Next we should subscribe to the topic.
```csharp
await bus.Subscribe<MessengerMessage>();
```
Finally we just publish new messages we get onto the topic
```csharp
var line = String.Empty;
do
{
    Console.Write("message:");
    line = Console.ReadLine();

    await bus.Publish(new MessengerMessage
    {
        CreateDateTime = DateTime.Now,
        Message = line,
        Sender = queueName
    });
}
while (string.IsNullOrWhiteSpace(line) == false);
```
Full example located here [here](FullExample.md)

## Don't like the convention based topic approach?
Make your own topic formater based using the ITopicFormatter
```csharp
public interface ITopicFormatter
{
    string FormatTopic(string topic);
}
```

Topic formaters are set when configuring the transport
Below you can see that we are going to us the attirbute based formated.
```csharp
Configure
    .With(activator)
    .Transport(t => 
    { 
        t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, topicFormatter: new YourCustomTopicFormatter()); 
    })
    .Routing(r => r.TypeBased().Map<string>(queueName))
    .Start();
```

Attribute based topic formater allows you to set an attributes for the topic name
```csharp
using Rebus.AwsSnsAndSqs;

namespace Rebus.AwsSnsAndSqsTests
{
    [TopicName(nameof(SomeMessageTopic))]
    public class SomeMessageTopic
    {
        public string Message { get; set; }
    }
}
``` 

Setup the transport to use attribute based topic
```csharp
Configure
    .With(activator)
    .Transport(t => 
    { 
        t.UseAmazonSnsAndSqs(workerQueueAddress: queueName, topicFormatter: new AttributeBasedTopicFormatter()); 
    })
    .Routing(r => r.TypeBased().Map<string>(queueName))
    .Start();
```

## Releases
Every version on nuget.org has a [GitHub Release](https://github.com/P47Phoenix/Rebus.AwsSnsAndSqs/releases) and a `v<version>` tag, with its test results, coverage and load test results attached.

## Load and perfomance tests
Load test results are located [here](LoadResults.md) (the original run against AWS).
Results may vary depending on network latency, region, cpu, etc.
CI runs the load test against LocalStack for every release (attached to the GitHub Release) and a short version on every pull request; those numbers are only comparable with each other.

Run it yourself: `dotnet run --project Rebus.AwsSnsAndSqsPerformanceTest -c Release -- --duration 300 --sizes 4,16,32,64,128 --output LoadResults.md`. Add `--max-in-flight 1000` against LocalStack, whose SNS-to-SQS delivery is far slower than its publish rate, and `--no-wait` to skip the final key press.

## Permissions
The permissions needed and example polcy documents are [here](PERMISSIONS.md)

## Contribute

Pull requests are welcomed from anyone.
[Here's how to contribute](CONTRIBUTE.md).
