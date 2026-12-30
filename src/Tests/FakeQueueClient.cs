namespace NServiceBus.Transport.AzureStorageQueues.Tests;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using global::Azure;
using global::Azure.Storage.Queues;
using global::Azure.Storage.Queues.Models;

public class FakeQueueClient(string queueUri = "http://localhost/queue") : QueueClient(new Uri(queueUri))
{
    public IReadOnlyCollection<(string messageId, string popReceipt)> DeletedMessages => deletedMessages;

    public IReadOnlyCollection<BinaryData> SentMessages => sentMessages;

    public Func<Task<Response>> DeleteMessageCallback = () => Task.FromResult(default(Response));

    public override async Task<Response> DeleteMessageAsync(string messageId, string popReceipt,
        CancellationToken cancellationToken = default)
    {
        var response = await DeleteMessageCallback();
        deletedMessages.Add((messageId, popReceipt));
        return response;
    }

    public override Task<Response<SendReceipt>> SendMessageAsync(BinaryData message, TimeSpan? timeToLive = null,
        TimeSpan? visibilityTimeout = null, CancellationToken cancellationToken = default)
    {
        sentMessages.Add(message);
        return Task.FromResult<Response<SendReceipt>>(null);
    }

    readonly List<(string messageId, string popReceipt)> deletedMessages = [];
    readonly List<BinaryData> sentMessages = [];
}