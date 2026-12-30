namespace NServiceBus.Transport.AzureStorageQueues
{
    using Azure.Transports.WindowsAzureStorageQueues;
    using global::Azure.Storage.Queues.Models;

    interface IMessageEnvelopeUnwrapper
    {
        /// <summary>
        /// Unwraps the NServiceBus envelope from the raw queue message.
        /// </summary>
        /// <returns>The envelope, or <see langword="null" /> when the raw message does not carry an NServiceBus envelope.</returns>
        MessageWrapper Unwrap(QueueMessage rawMessage);
    }
}