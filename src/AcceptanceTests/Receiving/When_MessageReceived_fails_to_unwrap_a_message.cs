namespace NServiceBus.Transport.AzureStorageQueues.AcceptanceTests
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using AcceptanceTesting;
    using AcceptanceTesting.Customization;
    using global::Azure.Storage.Queues;
    using NServiceBus.AcceptanceTesting.Support;
    using NServiceBus.AcceptanceTests;
    using NServiceBus.AcceptanceTests.EndpointTemplates;
    using NServiceBus.Azure.Transports.WindowsAzureStorageQueues;
    using NServiceBus.Extensibility;
    using NServiceBus.Features;
    using NUnit.Framework;
    using Testing;

    public class When_MessageReceived_fails_to_unwrap_a_message : NServiceBusAcceptanceTest
    {
        const string ErrorQueueAddress = "unclaimed-message-error";
        static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);
        static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

        [Test]
        public async Task Should_pass_the_raw_message_to_the_pipeline_when_the_message_carries_no_envelope()
        {
            var cloudEventId = Guid.NewGuid().ToString();

            var context = await Scenario.Define<Context>()
                .WithEndpoint<Receiver>(b => b.When((bus, c) => PushCloudEventAsync(typeof(Receiver), cloudEventId)))
                .Done(c => c.HandledOrderIds.Count > 0)
                .Run();

            Assert.That(context.HandledOrderIds.ToList(), Is.EquivalentTo(new[] { cloudEventId }));
        }

        [Test]
        public async Task Should_pass_the_raw_message_to_the_pipeline_when_the_configured_unwrapper_throws()
        {
            var cloudEventId = Guid.NewGuid().ToString();

            var context = await Scenario.Define<Context>()
                .WithEndpoint<FailingUnwrapperReceiver>(b => b.When((bus, c) => PushCloudEventAsync(typeof(FailingUnwrapperReceiver), cloudEventId)))
                .Done(c => c.HandledOrderIds.Count > 0)
                .Run();

            Assert.That(context.HandledOrderIds.ToList(), Is.EquivalentTo(new[] { cloudEventId }));
            Assert.That(context.Logs.Count(x => x.Message.StartsWith("The message envelope of the message with native ID", StringComparison.Ordinal)),
                Is.EqualTo(1), "the transport is expected to warn once about the envelope it could not read");
        }

        [Test]
        public async Task Should_complete_a_delayed_retry_of_a_native_message_that_carries_no_intent()
        {
            var cloudEventId = Guid.NewGuid().ToString();

            var context = await Scenario.Define<Context>()
                .WithEndpoint<RetryingReceiver>(b => b
                    .DoNotFailOnErrorMessages()
                    .When((bus, c) => PushCloudEventAsync(typeof(RetryingReceiver), cloudEventId)))
                .Done(c => c.HandledOrderIds.Count > 0)
                .Run();

            Assert.That(context.HandledOrderIds.ToList(), Is.EquivalentTo(new[] { cloudEventId }));
            Assert.That(context.DelayedRetriesOnHandled.ToList(), Is.EquivalentTo(new[] { "1" }),
                "the delayed retry is unwrapped by the envelope handler again instead of failing deserialization");
        }

        [Test]
        public async Task Should_move_the_raw_message_to_the_error_queue_when_no_envelope_handler_claims_it()
        {
            var cloudEventId = Guid.NewGuid().ToString();
            var cloudEvent = CreateCloudEvent(cloudEventId);
            var inputQueueName = QueueNameFor(typeof(UnclaimedMessageReceiver));
            var errorQueueName = BackwardsCompatibleQueueNameSanitizerForTests.Sanitize(ErrorQueueAddress);

            var context = await Scenario.Define<Context>()
                .WithEndpoint<UnclaimedMessageReceiver>(b => b
                    .DoNotFailOnErrorMessages()
                    .When(async (bus, c) =>
                    {
                        await PushToQueueAsync(inputQueueName, cloudEvent);
                        c.ErrorQueueEnvelope = await WaitForEnvelopeCarryingAsync(errorQueueName, cloudEvent);
                    }))
                .Done(c => c.ErrorQueueEnvelope != null)
                .Run();

            Assert.That(Encoding.UTF8.GetString(context.ErrorQueueEnvelope.Body), Is.EqualTo(cloudEvent),
                "the error queue copy carries the body the transport received");
            Assert.That(await WaitForEmptyQueueAsync(inputQueueName), Is.True,
                "the input queue is drained instead of redelivering the message");
        }

        static Task PushCloudEventAsync(Type endpointType, string cloudEventId) =>
            PushToQueueAsync(QueueNameFor(endpointType), CreateCloudEvent(cloudEventId));

        static Task PushToQueueAsync(string queueName, string body) =>
            new QueueClient(Utilities.GetEnvConfiguredConnectionString(), queueName).SendMessageAsync(body);

        static string QueueNameFor(Type endpointType) =>
            BackwardsCompatibleQueueNameSanitizerForTests.Sanitize(Conventions.EndpointNamingConvention(endpointType));

        static string CreateCloudEvent(string cloudEventId, string type = "com.example.order.placed") =>
            JsonSerializer.Serialize(new
            {
                specversion = "1.0",
                id = cloudEventId,
                type,
                source = "/acceptance-tests",
                datacontenttype = "application/json",
                data = new { OrderId = cloudEventId }
            });

        static async Task<MessageWrapper> WaitForEnvelopeCarryingAsync(string queueName, string expectedBody)
        {
            var queueClient = new QueueClient(Utilities.GetEnvConfiguredConnectionString(), queueName);
            var deadline = DateTime.UtcNow + WaitTimeout;
            MessageWrapper match = null;

            while (DateTime.UtcNow < deadline && match == null)
            {
                var received = await queueClient.ReceiveMessagesAsync(32);

                foreach (var message in received.Value)
                {
                    if (match == null
                        && TryReadEnvelope(message.MessageText, out var envelope)
                        && Encoding.UTF8.GetString(envelope.Body).Contains(expectedBody, StringComparison.Ordinal))
                    {
                        match = envelope;
                    }

                    await queueClient.DeleteMessageAsync(message.MessageId, message.PopReceipt);
                }

                if (match == null)
                {
                    await Task.Delay(PollInterval);
                }
            }

            return match;
        }

        static async Task<bool> WaitForEmptyQueueAsync(string queueName)
        {
            var queueClient = new QueueClient(Utilities.GetEnvConfiguredConnectionString(), queueName);
            var deadline = DateTime.UtcNow + WaitTimeout;

            while (DateTime.UtcNow < deadline)
            {
                var properties = await queueClient.GetPropertiesAsync();

                if (properties.Value.ApproximateMessagesCount == 0)
                {
                    return true;
                }

                await Task.Delay(PollInterval);
            }

            return false;
        }

        static bool TryReadEnvelope(string messageText, out MessageWrapper envelope)
        {
            envelope = null;
            var buffer = new byte[messageText.Length];

            if (!Convert.TryFromBase64String(messageText, buffer, out var written))
            {
                return false;
            }

            try
            {
                envelope = JsonSerializer.Deserialize<MessageWrapper>(buffer.AsSpan(0, written));
            }
            catch (JsonException)
            {
                return false;
            }

            return envelope != null;
        }

        class Context : ScenarioContext
        {
            public ConcurrentQueue<string> UnwrappedEventIds { get; } = new();
            public ConcurrentQueue<string> HandledOrderIds { get; } = new();
            public ConcurrentQueue<string> DelayedRetriesOnHandled { get; } = new();
            public MessageWrapper ErrorQueueEnvelope { get; set; }
        }

        class CloudEventsUnwrappingFeature : Feature
        {
            protected override void Setup(FeatureConfigurationContext context) => context.AddEnvelopeHandler<CloudEventsEnvelopeHandler>();
        }

        class CloudEventsEnvelopeHandler : IEnvelopeHandler
        {
            public CloudEventsEnvelopeHandler(Context testContext) => this.testContext = testContext;

            public Dictionary<string, string> UnwrapEnvelope(string nativeMessageId, IDictionary<string, string> incomingHeaders,
                ReadOnlySpan<byte> incomingBody, ContextBag extensions, IBufferWriter<byte> bodyWriter)
            {
                // Core sets the intent on every message it sends and does not add it to a delayed retry of a message from a
                // native producer, so a message that carries it is left for Core to process.
                if (incomingHeaders.ContainsKey(Headers.MessageIntent))
                {
                    return null;
                }

                var text = Encoding.UTF8.GetString(incomingBody);

                if (!text.Contains("\"specversion\"", StringComparison.Ordinal))
                {
                    return null;
                }

                using var cloudEvent = JsonDocument.Parse(text);
                var eventId = cloudEvent.RootElement.GetProperty("id").GetString();
                var orderBytes = Encoding.UTF8.GetBytes(cloudEvent.RootElement.GetProperty("data").GetRawText());

                bodyWriter.Write(orderBytes);

                testContext.UnwrappedEventIds.Enqueue(eventId);

                return new Dictionary<string, string>(incomingHeaders)
                {
                    [Headers.MessageId] = eventId,
                    [Headers.ContentType] = "application/json",
                    [Headers.EnclosedMessageTypes] = typeof(OrderPlaced).AssemblyQualifiedName,
                    [TestIndependence.HeaderName] = testContext.TestRunId.ToString()
                };
            }

            readonly Context testContext;
        }

        class Receiver : EndpointConfigurationBuilder
        {
            public Receiver()
            {
                var transport = new AzureStorageQueueTransport(Utilities.GetEnvConfiguredConnectionString(), useNativeDelayedDeliveries: false)
                {
                    QueueNameSanitizer = BackwardsCompatibleQueueNameSanitizerForTests.Sanitize
                };

                EndpointSetup(new CustomizedServer(transport), (config, rd) =>
                {
                    config.LimitMessageProcessingConcurrencyTo(1);
                    config.EnableFeature<CloudEventsUnwrappingFeature>();
                });
            }

            class OrderPlacedHandler : IHandleMessages<OrderPlaced>
            {
                public OrderPlacedHandler(Context testContext) => this.testContext = testContext;

                public Task Handle(OrderPlaced message, IMessageHandlerContext context)
                {
                    testContext.HandledOrderIds.Enqueue(message.OrderId);

                    return Task.CompletedTask;
                }

                readonly Context testContext;
            }
        }

        class FailingUnwrapperReceiver : EndpointConfigurationBuilder
        {
            public FailingUnwrapperReceiver()
            {
                var transport = new AzureStorageQueueTransport(Utilities.GetEnvConfiguredConnectionString(), useNativeDelayedDeliveries: false)
                {
                    MessageUnwrapper = message => throw new Exception("Custom unwrapper failed"),
                    QueueNameSanitizer = BackwardsCompatibleQueueNameSanitizerForTests.Sanitize
                };

                EndpointSetup(new CustomizedServer(transport), (config, rd) =>
                {
                    config.LimitMessageProcessingConcurrencyTo(1);
                    config.EnableFeature<CloudEventsUnwrappingFeature>();
                });
            }

            class OrderPlacedHandler : IHandleMessages<OrderPlaced>
            {
                public OrderPlacedHandler(Context testContext) => this.testContext = testContext;

                public Task Handle(OrderPlaced message, IMessageHandlerContext context)
                {
                    testContext.HandledOrderIds.Enqueue(message.OrderId);

                    return Task.CompletedTask;
                }

                readonly Context testContext;
            }
        }

        class RetryingReceiver : EndpointConfigurationBuilder
        {
            public RetryingReceiver() =>
                EndpointSetup<DefaultServer>((config, rd) =>
                {
                    config.Recoverability()
                        .Delayed(delayed => delayed.NumberOfRetries(1).TimeIncrease(TimeSpan.FromSeconds(1)))
                        .Immediate(immediate => immediate.NumberOfRetries(0));
                    config.LimitMessageProcessingConcurrencyTo(1);
                    config.EnableFeature<CloudEventsUnwrappingFeature>();
                });

            class RetryingOrderPlacedHandler : IHandleMessages<OrderPlaced>
            {
                public RetryingOrderPlacedHandler(Context testContext) => this.testContext = testContext;

                public Task Handle(OrderPlaced message, IMessageHandlerContext context)
                {
                    var delayedRetries = context.MessageHeaders.GetValueOrDefault(Headers.DelayedRetries, "0");

                    if (delayedRetries != "1")
                    {
                        throw new Exception("Failing the first attempt so the message is retried after a delay");
                    }

                    testContext.HandledOrderIds.Enqueue(message.OrderId);
                    testContext.DelayedRetriesOnHandled.Enqueue(delayedRetries);

                    return Task.CompletedTask;
                }

                readonly Context testContext;
            }
        }

        class UnclaimedMessageReceiver : EndpointConfigurationBuilder
        {
            public UnclaimedMessageReceiver()
            {
                var transport = new AzureStorageQueueTransport(Utilities.GetEnvConfiguredConnectionString(), useNativeDelayedDeliveries: false)
                {
                    QueueNameSanitizer = BackwardsCompatibleQueueNameSanitizerForTests.Sanitize
                };

                EndpointSetup(new ServerWithoutTestIndependence(transport), (config, rd) =>
                {
                    config.SendFailedMessagesTo(ErrorQueueAddress);
                    config.LimitMessageProcessingConcurrencyTo(1);
                    config.EnableFeature<NeverClaimingEnvelopeFeature>();
                });
            }
        }

        class NeverClaimingEnvelopeFeature : Feature
        {
            protected override void Setup(FeatureConfigurationContext context) =>
                context.AddEnvelopeHandler<NeverClaimingEnvelopeHandler>();
        }

        class NeverClaimingEnvelopeHandler : IEnvelopeHandler
        {
            public Dictionary<string, string> UnwrapEnvelope(string nativeMessageId, IDictionary<string, string> incomingHeaders,
                ReadOnlySpan<byte> incomingBody, ContextBag extensions, IBufferWriter<byte> bodyWriter) => null;
        }

        // The test-independence skip behavior drops a message whose headers carry no run ID, which is what a raw message
        // no envelope handler claims looks like. This template leaves both test-independence behaviors out so the message
        // reaches Core's failure handling.
        class ServerWithoutTestIndependence : DefaultServer
        {
            public ServerWithoutTestIndependence(AzureStorageQueueTransport transport) =>
                TransportConfiguration = new TransportWithoutTestIndependence(transport);

            class TransportWithoutTestIndependence : IConfigureEndpointTestExecution
            {
                public TransportWithoutTestIndependence(AzureStorageQueueTransport transport) => this.transport = transport;

                public Task Configure(string endpointName, EndpointConfiguration configuration, RunSettings settings, PublisherMetadata publisherMetadata)
                {
                    configuration.UseTransport(transport);

                    return Task.CompletedTask;
                }

                public Task Cleanup() => Task.CompletedTask;

                readonly AzureStorageQueueTransport transport;
            }
        }

        public class OrderPlaced : IMessage
        {
            public string OrderId { get; set; }
        }
    }
}
