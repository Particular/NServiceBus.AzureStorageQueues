namespace NServiceBus.Transport.AzureStorageQueues.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using Azure.Transports.WindowsAzureStorageQueues;
    using global::Azure.Storage.Queues.Models;
    using NServiceBus;
    using NUnit.Framework;
    using Serialization;
    using Settings;
    using Unicast.Messages;

    [TestFixture]
    public class DefaultMessageEnvelopeUnwrapperTests
    {
        [Test]
        public void Unwrap_WhenMessageIsNotBase64_ReturnsNull()
        {
            var unwrapper = new DefaultMessageEnvelopeUnwrapper(CreateSerializer());
            var rawMessage = QueuesModelFactory.QueueMessage("native-id", "pop-receipt", CloudEventsPayload, 1);

            Assert.That(unwrapper.Unwrap(rawMessage), Is.Null);
        }

        [Test]
        public void Unwrap_WhenMessageCarriesAnEnvelope_ReturnsTheEnvelope()
        {
            var serializer = CreateSerializer();
            var unwrapper = new DefaultMessageEnvelopeUnwrapper(serializer);

            var envelope = new MessageWrapper
            {
                Id = "envelope-id",
                Headers = [],
                Body = Encoding.UTF8.GetBytes("body"),
                MessageIntent = MessageIntent.Publish,
                CorrelationId = "correlation-id"
            };

            var rawMessage = QueuesModelFactory.QueueMessage("native-id", "pop-receipt",
                MessageWrapperHelper.ConvertToBase64String(envelope, serializer), 1);

            var unwrapped = unwrapper.Unwrap(rawMessage);

            Assert.That(unwrapped, Is.Not.Null);
            Assert.That(unwrapped.Id, Is.EqualTo("envelope-id"));
            Assert.That(unwrapped.Headers[Headers.MessageIntent], Is.EqualTo(MessageIntent.Publish.ToString()));
            Assert.That(unwrapped.Headers[Headers.CorrelationId], Is.EqualTo("correlation-id"));
        }

        [Test]
        public void Unwrap_WhenEnvelopeCarriesNoIntent_DoesNotAddTheIntentHeader()
        {
            var serializer = CreateSerializer();
            var unwrapper = new DefaultMessageEnvelopeUnwrapper(serializer);

            var envelope = new MessageWrapper
            {
                Id = "envelope-id",
                Headers = [],
                Body = Encoding.UTF8.GetBytes("body")
            };

            var rawMessage = QueuesModelFactory.QueueMessage("native-id", "pop-receipt",
                MessageWrapperHelper.ConvertToBase64String(envelope, serializer), 1);

            var unwrapped = unwrapper.Unwrap(rawMessage);

            Assert.That(unwrapped, Is.Not.Null);
            Assert.That(unwrapped.Headers.ContainsKey(Headers.MessageIntent), Is.False);
        }

        internal static MessageWrapperSerializer CreateSerializer()
        {
            var settings = new SettingsHolder();
            var conventions = settings.GetOrCreate<Conventions>();
            var registry = new MessageMetadataRegistry();
            registry.Initialize(conventions.IsMessageType, true);
            settings.Set(registry);
            settings.Set(AzureStorageQueueTransport.SerializerSettingsKey,
                Tuple.Create<SerializationDefinition, SettingsHolder>(new XmlSerializer(), settings));

            return new MessageWrapperSerializer(
                AzureStorageQueueTransport.GetMainSerializerHack(MessageWrapperSerializer.GetMapper(), settings));
        }

        const string CloudEventsPayload =
            """
            {"specversion":"1.0","id":"ce-1","type":"com.example.created","source":"/examples","datacontenttype":"application/json","data":{"orderId":"42"}}
            """;
    }
}
