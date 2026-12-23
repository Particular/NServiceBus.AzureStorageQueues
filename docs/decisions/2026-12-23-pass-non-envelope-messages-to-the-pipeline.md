# Pass messages without an NServiceBus envelope to the pipeline

## Context

Azure Storage Queues carries messages this transport did not send. An external producer, such as an Event Grid or Event Hub writer, puts a CloudEvents JSON document on the same queue an endpoint reads.

The transport wraps every message it sends in a `MessageWrapper` serialized as base64 text. On receive, `IMessageEnvelopeUnwrapper` reads that envelope. A body that is not a base64 `MessageWrapper` cannot be read.

Constraints that shaped the decision:

- A message the transport cannot read must not stay in the input queue forever. Issue #405 records the infinite-redelivery symptom, and PR #407 `Move poisonous messages to the error queue` made the transport move the message out of the input queue when unwrapping failed.
- NServiceBus Core owns unwrapping for formats the transport does not know. `IEnvelopeHandler` implementations are registered on the endpoint and run after the transport calls `OnMessage`. See [NServiceBus: envelope handlers](https://github.com/Particular/NServiceBus/blob/master/docs/envelope-handlers.md).
- Core runs its envelope handlers only on a message that reached the pipeline. A transport that discards the message during unwrap denies those handlers their input.
- A message moved to the error queue must keep a shape a retry can replay. The transport stores the body and adds `FaultsHeaderKeys.FailedQ` so the message can be replayed to its source queue.

## Decision

`MessageRetrieved.Unwrap` no longer moves an unreadable message to the error queue and no longer throws. When `IMessageEnvelopeUnwrapper` returns `null` or throws, the transport builds a native `MessageWrapper` carrying the native message ID, no headers, and the raw body, and passes it into the pipeline. `DefaultMessageEnvelopeUnwrapper` returns `null` instead of throwing `SerializationException`.

`MoveToErrorQueueWithMinimalFaultHeaders` sends the raw message unchanged when no envelope was read. It re-wraps with fault headers only for a message that carried one.

## Consequences

- A raw message reaches Core's envelope handlers. A handler that recognizes the format supplies what [a native message must provide](https://github.com/Particular/NServiceBus/blob/master/docs/native-integration.md#what-a-native-message-must-provide): a unique message ID, a content type, and `NServiceBus.EnclosedMessageTypes`.
- A raw message no envelope handler claims is treated by Core as a standard NServiceBus message, per the envelope-handlers contract. It fails deserialization and follows the endpoint's recoverability policy. `DefaultRecoverabilityPolicy` returns `MoveToError` once immediate and delayed retries are exhausted, so the message reaches the error queue instead of looping.
- An unreadable message reaches the error queue later than it did when unwrap moved it there directly: after the endpoint's retry budget rather than during unwrap. The cost is the endpoint's configured retry delay, bounded by that configuration.
- A custom `MessageUnwrapper` that throws no longer stops the message. The transport logs a warning naming the native ID and passes the raw body on, so a broken unwrapper produces warnings and error-queue messages instead of an immediate move.
- The transport cannot separate "not an envelope" from "corrupted envelope". Both are passed on, so a corrupted NServiceBus message costs the endpoint its retry budget before landing in the error queue. Accepted: the unwrap result carries no signal that distinguishes the two, and Core's policy bounds the cost.
- `Unwrap` became synchronous. The method no longer performs I/O, so the error-queue send moved out of it and the receive path lost one `await`.

## Alternative approaches

- Keep the error-queue move behind an opt-in switch. Rejected: the default would keep blocking the Core seam for every endpoint that leaves the switch alone, and the transport would carry both paths indefinitely.
- Detect CloudEvents in the transport and unwrap them there. Rejected: Core centralizes this in `IEnvelopeHandler`. A transport-local CloudEvents path forks format handling across every transport that wants the same support.
- Move the drop to the point where Core reports that no envelope handler matched. Not available: unwrap runs before `OnMessage` returns control, so the transport has no handler outcome to branch on.
- Re-wrap the raw body in an NServiceBus envelope when moving it to the error queue. Rejected: the stored message would claim an envelope it never had, and a retry would replay a body that no longer matches what the producer sent.

## Records

- Implemented in the pull request that accompanies this change. Add the number when the pull request is opened.
- [NServiceBus: envelope handlers](https://github.com/Particular/NServiceBus/blob/master/docs/envelope-handlers.md) — the Core contract that owns unwrapping an unknown envelope format.
- Issue #405 and PR #407 — the infinite-redelivery problem the unwrap-time move addressed.
