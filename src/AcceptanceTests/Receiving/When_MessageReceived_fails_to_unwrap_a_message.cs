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
    using NServiceBus.AcceptanceTests;
    using NServiceBus.Extensibility;
    using NServiceBus.Features;
    using NUnit.Framework;
    using Testing;

    public class When_MessageReceived_fails_to_unwrap_a_message : NServiceBusAcceptanceTest
    {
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

        static Task PushCloudEventAsync(Type endpointType, string cloudEventId)
        {
            var queueName = BackwardsCompatibleQueueNameSanitizerForTests.Sanitize(Conventions.EndpointNamingConvention(endpointType));
            var queueClient = new QueueClient(Utilities.GetEnvConfiguredConnectionString(), queueName);

            var cloudEvent = JsonSerializer.Serialize(new
            {
                specversion = "1.0",
                id = cloudEventId,
                type = "com.example.order.placed",
                source = "/acceptance-tests",
                datacontenttype = "application/json",
                data = new { OrderId = cloudEventId }
            });

            return queueClient.SendMessageAsync(cloudEvent);
        }

        class Context : ScenarioContext
        {
            public ConcurrentQueue<string> UnwrappedEventIds { get; } = new();
            public ConcurrentQueue<string> HandledOrderIds { get; } = new();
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

                return new Dictionary<string, string>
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

        public class OrderPlaced : IMessage
        {
            public string OrderId { get; set; }
        }
    }
}
