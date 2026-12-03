# 7.0.0

* Targets Rebus 8.11 (netstandard2.0, net8.0). net452 dropped.
* AWSSDK 3.7.
* Receive uses Rebus 8 ACK/NACK; failed messages become visible immediately, also during shutdown.
* Expired messages are deleted once (no second delete/visibility change on an invalid receipt handle).
* `rbs2-delivery-count` is set from SQS' ApproximateReceiveCount.
* Fixed: unsubscribing never removed the SNS subscription (it compared the subscription ARN with the queue ARN); subscription lookups follow pagination.
* Queue ARNs are read from the queue's QueueArn attribute (works with LocalStack and other endpoints).
* Topic ARN lookups are async, cached per transport configuration, and retried after failures.
* Attribute based topics now work on every target framework.
* See "Upgrading from 6.x" in the README for serializer compatibility with 6.x services.

