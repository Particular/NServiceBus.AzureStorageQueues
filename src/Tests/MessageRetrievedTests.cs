namespace NServiceBus.Transport.AzureStorageQueues.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Azure.Transports.WindowsAzureStorageQueues;
    using global::Azure.Storage.Queues.Models;
    using NServiceBus.Extensibility;
    using NServiceBus.Faults;
    using NUnit.Framework;

    [TestFixture]
    public class MessageRetrievedTests
    {
        [Test]
        public void Ack_WhenExpired_ThrowsLeaseTimeout()
        {
            var message = QueuesModelFactory.QueueMessage("MessageId", "PopReceipt", "", 1, nextVisibleOn: DateTimeOffset.UtcNow.Subtract(TimeSpan.FromSeconds(30)));

            var messageRetrieved = new MessageRetrieved(null, null, message, null, null, DateTimeOffset.UtcNow, TimeProvider.System);

            Assert.ThrowsAsync<LeaseTimeoutException>(async () => await messageRetrieved.Ack());
        }

        [Test]
        public void Ack_WhenProcessingTakesLongerThanLease_ThrowsLeaseTimeout()
        {
            var fakeTimeProvider = new FakeTimeProvider();
            fakeTimeProvider.Timestamps.Enqueue(0);
            fakeTimeProvider.Timestamps.Enqueue(200 * fakeTimeProvider.TimestampFrequency);

            var message = QueuesModelFactory.QueueMessage("MessageId", "PopReceipt", "", 1, nextVisibleOn: DateTimeOffset.UtcNow.Add(TimeSpan.FromMilliseconds(5)));

            var messageRetrieved = new MessageRetrieved(null, null, message, null, null, DateTimeOffset.UtcNow, fakeTimeProvider);

            Assert.ThrowsAsync<LeaseTimeoutException>(async () => await messageRetrieved.Ack());
        }

        [Test]
        public void Nack_WhenExpired_ThrowsLeaseTimeout()
        {
            var message = QueuesModelFactory.QueueMessage("MessageId", "PopReceipt", "", 1, nextVisibleOn: DateTimeOffset.UtcNow.Subtract(TimeSpan.FromSeconds(30)));

            var messageRetrieved = new MessageRetrieved(null, null, message, null, null, DateTimeOffset.UtcNow, TimeProvider.System);

            Assert.ThrowsAsync<LeaseTimeoutException>(async () => await messageRetrieved.Nack());
        }

        [Test]
        public void Nack_WhenProcessingTakesLongerThanLease_ThrowsLeaseTimeout()
        {
            var fakeTimeProvider = new FakeTimeProvider();
            fakeTimeProvider.Timestamps.Enqueue(0);
            fakeTimeProvider.Timestamps.Enqueue(200 * fakeTimeProvider.TimestampFrequency);

            var message = QueuesModelFactory.QueueMessage("MessageId", "PopReceipt", "", 1, nextVisibleOn: DateTimeOffset.UtcNow.Add(TimeSpan.FromMilliseconds(5)));

            var messageRetrieved = new MessageRetrieved(null, null, message, null, null, DateTimeOffset.UtcNow, fakeTimeProvider);

            Assert.ThrowsAsync<LeaseTimeoutException>(async () => await messageRetrieved.Nack());
        }

        [Test]
        public void Unwrap_WhenUnwrapperReturnsNull_ReturnsNativeMessageWrapper()
        {
            var message = QueuesModelFactory.QueueMessage("native-id", "pop-receipt", RawBody, 1);
            var messageRetrieved = new MessageRetrieved(new NullEnvelopeUnwrapper(), null, message, null, null, DateTimeOffset.UtcNow, TimeProvider.System);

            var unwrapped = messageRetrieved.Unwrap();

            Assert.That(unwrapped.Id, Is.EqualTo("native-id"));
            Assert.That(unwrapped.Headers, Is.Empty);
            Assert.That(unwrapped.Body, Is.EqualTo(Encoding.UTF8.GetBytes(RawBody)));
        }

        [Test]
        public void Unwrap_WhenUnwrapperThrows_ReturnsNativeMessageWrapper()
        {
            var message = QueuesModelFactory.QueueMessage("native-id", "pop-receipt", RawBody, 1);
            var messageRetrieved = new MessageRetrieved(new ThrowingEnvelopeUnwrapper(), null, message, null, null, DateTimeOffset.UtcNow, TimeProvider.System);

            var unwrapped = messageRetrieved.Unwrap();

            Assert.That(unwrapped.Id, Is.EqualTo("native-id"));
            Assert.That(unwrapped.Body, Is.EqualTo(Encoding.UTF8.GetBytes(RawBody)));
        }

        [Test]
        public void Unwrap_WhenUnwrapperThrowsForCancelledToken_Throws()
        {
            var message = QueuesModelFactory.QueueMessage("native-id", "pop-receipt", RawBody, 1);
            var messageRetrieved = new MessageRetrieved(new CancellingEnvelopeUnwrapper(), null, message, null, null, DateTimeOffset.UtcNow, TimeProvider.System);
            using var cancellationTokenSource = new CancellationTokenSource();
            cancellationTokenSource.Cancel();

            Assert.ThrowsAsync<OperationCanceledException>(async () => await Task.Run(() => messageRetrieved.Unwrap(cancellationTokenSource.Token), CancellationToken.None));
        }

        [Test]
        public async Task MoveToErrorQueueWithMinimalFaultHeaders_WhenMessageIsNotAnEnvelope_MovesRawBodyUnchanged()
        {
            var message = QueuesModelFactory.QueueMessage("native-id", "pop-receipt", RawBody, 1);
            var errorQueue = new FakeQueueClient();
            var messageRetrieved = new MessageRetrieved(new NullEnvelopeUnwrapper(), null, message, new FakeQueueClient(), errorQueue, DateTimeOffset.UtcNow, TimeProvider.System);

            await messageRetrieved.MoveToErrorQueueWithMinimalFaultHeaders(CreateErrorContext());

            Assert.That(errorQueue.SentMessages.Single().ToString(), Is.EqualTo(RawBody));
        }

        [Test]
        public async Task MoveToErrorQueueWithMinimalFaultHeaders_WhenMessageCarriesAnEnvelope_RewrapsWithFaultHeaders()
        {
            var serializer = DefaultMessageEnvelopeUnwrapperTests.CreateSerializer();
            var envelope = new MessageWrapper
            {
                Id = "envelope-id",
                Headers = [],
                Body = Encoding.UTF8.GetBytes("body"),
                MessageIntent = MessageIntent.Send
            };
            var message = QueuesModelFactory.QueueMessage("native-id", "pop-receipt", MessageWrapperHelper.ConvertToBase64String(envelope, serializer), 1);

            var errorQueue = new FakeQueueClient();
            var messageRetrieved = new MessageRetrieved(new DefaultMessageEnvelopeUnwrapper(serializer), serializer, message, new FakeQueueClient("http://localhost/input-queue"), errorQueue, DateTimeOffset.UtcNow, TimeProvider.System);

            await messageRetrieved.MoveToErrorQueueWithMinimalFaultHeaders(CreateErrorContext());

            var movedEnvelope = serializer.Deserialize(Convert.FromBase64String(errorQueue.SentMessages.Single().ToString()));

            Assert.That(movedEnvelope.Id, Is.EqualTo("envelope-id"));
            Assert.That(movedEnvelope.Headers[FaultsHeaderKeys.FailedQ], Is.EqualTo("input-queue"));
            Assert.That(movedEnvelope.Headers["NServiceBus.ExceptionInfo.ExceptionType"], Is.EqualTo(typeof(InvalidOperationException).FullName));
        }

        static ErrorContext CreateErrorContext() => new(new InvalidOperationException("boom"), [], "native-id", Array.Empty<byte>(), new TransportTransaction(), 0, "receive-address", new ContextBag());

        class NullEnvelopeUnwrapper : IMessageEnvelopeUnwrapper
        {
            public MessageWrapper Unwrap(QueueMessage rawMessage) => null;
        }

        class ThrowingEnvelopeUnwrapper : IMessageEnvelopeUnwrapper
        {
            public MessageWrapper Unwrap(QueueMessage rawMessage) => throw new InvalidOperationException("unwrapper failed");
        }

        class CancellingEnvelopeUnwrapper : IMessageEnvelopeUnwrapper
        {
            public MessageWrapper Unwrap(QueueMessage rawMessage) => throw new OperationCanceledException();
        }

        class FakeTimeProvider : TimeProvider
        {
            public Queue<long> Timestamps { get; } = new();
            public override long GetTimestamp() => Timestamps.TryDequeue(out var timeStamp) ? timeStamp : base.GetTimestamp();
        }

        const string RawBody = "{\"specversion\":\"1.0\",\"id\":\"ce-1\",\"type\":\"com.example.created\"}";
    }
}