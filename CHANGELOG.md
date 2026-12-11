# 8.2.x

* SQS messages whose body is not a Rebus envelope (bad JSON, bad base64, an SNS notification with a bad Message) go to the error queue on the first receive, with `sqs-read-error` and `sqs-message-id` headers and the raw body. Before, they were redelivered forever (#17).
* `AmazonSnsAndSqsTransportOptions.PublishOnCommit` (default `false`): SNS publishes from a handler are sent when its transaction commits, like SQS sends, so a handler that throws publishes nothing (#16). Still at-least-once: see the README for commit failures and `RebusTransactionScope`.
* Fixed (after 8.2.48): with `ErrorHandlerMode.NextDelivery`, or a custom `IErrorHandler` that sends through the receive transaction, dead-lettered messages were deleted without reaching the error queue. The transport now runs the error handler in its own transaction.
* Fixed (after 8.2.48): with second-level retries, the SQS sends and SNS publishes buffered by the failed attempt went out along with the `IFailed<T>` dispatch. They are now dropped, as Rebus does for its own transports.
* Fixed: a message type without an SNS attribute mapper published in the same transaction after a mapped one inherited the mapped one's SNS attributes.
* SQS batch sends use positional entry IDs instead of the Rebus message ID, so messages without an ID (or with characters SQS does not allow in an entry ID) can be sent, e.g. to the error queue.

# 8.1.x

* Targets netstandard2.0 and net10.0. net8.0 is dropped because .NET 8 is out of support; .NET 8 apps use the netstandard2.0 build. No API changes. Apps that target net8.0 may see the AWS SDK's System.IO.Hashing "doesn't support net8.0" warning (see the README).
* `AmazonSnsAndSqsTransportOptions.PrepareCreateQueueRequest` / `PrepareCreateTopicRequest`: set attributes or tags (KMS, retention, ...) on the queues and topics the transport creates. Also works for the one-way client. Ported from #11 by @cesarturotz.
* Tests: ack deletes the message, nack on shutdown makes it visible straight away, SNS attribute mapping with a subscription filter policy, and a message close to the size limit (#15).
* Security: the netstandard2.0 build depends on System.Text.Json 11.0.1, which fixes CVE-2026-128145 (GHSA-jhxf-6qff-p2jg, denial of service). Rebus 8.11 pulls in the affected 11.0.0. net10.0 apps use the framework copy: install the latest .NET 10 runtime.

# 8.0.x

* From 8.0.28, CI posts a test, coverage and performance report on every PR, and every release gets a tag and a GitHub Release with its test results, coverage and load test results.

* AWS SDK for .NET v4 (AWSSDK.Core 4.1, SQS 4.1, SNS 4.1). Major version bump because SDK types are part of the public API.
* SQS queue policy built without the removed `Amazon.Auth.AccessControlPolicy` classes; recognizes statements written by earlier versions.
* `FailbackAmazonCredentialsFactory` uses `DefaultAWSCredentialsIdentityResolver`.
* Guards for SDK v4's null collections (no reliance on the global `AWSConfigs.InitializeCollections`).

# 7.0.x

* Targets Rebus 8.11 (netstandard2.0, net8.0). net452 dropped.
* AWSSDK 3.7.
* Receive uses Rebus 8 ACK/NACK; failed messages become visible immediately, also during shutdown.
* Expired messages are deleted once (no second delete/visibility change on an invalid receipt handle).
* `rbs2-delivery-count` is set from SQS' ApproximateReceiveCount.
* Fixed: unsubscribing never removed the SNS subscription (it compared the subscription ARN with the queue ARN); subscription lookups follow pagination. **Behaviour change**, see the README upgrade notes.
* Subscribing always re-applies the queue policy that lets the topic deliver (recreated queues kept the subscription but lost the policy).
* Queue ARNs are read from the queue's QueueArn attribute (works with LocalStack and other endpoints).
* Topic ARN lookups are async, cached per transport configuration, and retried after failures.
* Attribute based topics now work on every target framework.
* See "Upgrading from 6.x" in the README for serializer compatibility with 6.x services.

