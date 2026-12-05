namespace NServiceBus.Transport.AzureStorageQueues.Tests
{
    using System;
    using NUnit.Framework;

    [TestFixture]
    public class DegreeOfReceiveParallelismTests
    {
        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(33)]
        public void Should_reject_values_outside_the_allowed_range(int degreeOfReceiveParallelism)
        {
            var transport = new AzureStorageQueueTransport("UseDevelopmentStorage=true");

            Assert.That(() => transport.DegreeOfReceiveParallelism = degreeOfReceiveParallelism, Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(transport.DegreeOfReceiveParallelism, Is.Null);
        }

        [TestCase(1)]
        [TestCase(32)]
        public void Should_accept_values_inside_the_allowed_range(int degreeOfReceiveParallelism)
        {
            var transport = new AzureStorageQueueTransport("UseDevelopmentStorage=true")
            {
                DegreeOfReceiveParallelism = degreeOfReceiveParallelism
            };

            Assert.That(transport.DegreeOfReceiveParallelism, Is.EqualTo(degreeOfReceiveParallelism));
        }

        [Test]
        public void Should_accept_a_valid_value_after_a_rejected_value()
        {
            var transport = new AzureStorageQueueTransport("UseDevelopmentStorage=true");

            Assert.That(() => transport.DegreeOfReceiveParallelism = 0, Throws.TypeOf<ArgumentOutOfRangeException>());

            transport.DegreeOfReceiveParallelism = 5;

            Assert.That(transport.DegreeOfReceiveParallelism, Is.EqualTo(5));
        }

        [Test]
        public void Should_accept_null_to_use_the_calculated_default()
        {
            var transport = new AzureStorageQueueTransport("UseDevelopmentStorage=true")
            {
                DegreeOfReceiveParallelism = 5
            };

            transport.DegreeOfReceiveParallelism = null;

            Assert.That(transport.DegreeOfReceiveParallelism, Is.Null);
        }
    }
}