using Shouldly;
using Streamit.Desktop.Services.CredentialStore;

namespace Streamit.Tests;

[TestClass]
public sealed class InMemoryBackendTests
{
    [TestMethod]
    public void StoreThenRetrieve_ReturnsValue()
    {
        var backend = new InMemoryBackend();
        var value = "secret"u8.ToArray();

        backend.Store("service", "key", value, "label");
        var retrieved = backend.Retrieve("service", "key");

        retrieved.ShouldNotBeNull();
        retrieved.ShouldBe(value);
    }

    [TestMethod]
    public void Retrieve_MissingKey_ReturnsNull()
    {
        var backend = new InMemoryBackend();

        backend.Retrieve("service", "nonexistent").ShouldBeNull();
    }

    [TestMethod]
    public void Store_Upserts_ExistingKey()
    {
        var backend = new InMemoryBackend();

        backend.Store("service", "key", "first"u8.ToArray(), "label");
        backend.Store("service", "key", "second"u8.ToArray(), "label");

        backend.Retrieve("service", "key").ShouldBe("second"u8.ToArray());
    }

    [TestMethod]
    public void Remove_ExistingKey_ReturnsTrue()
    {
        var backend = new InMemoryBackend();
        backend.Store("service", "key", "value"u8.ToArray(), "label");

        backend.Remove("service", "key").ShouldBeTrue();
        backend.Retrieve("service", "key").ShouldBeNull();
    }

    [TestMethod]
    public void Remove_MissingKey_ReturnsFalse()
    {
        var backend = new InMemoryBackend();

        backend.Remove("service", "nonexistent").ShouldBeFalse();
    }

    [TestMethod]
    public void Store_DifferentServices_AreIsolated()
    {
        var backend = new InMemoryBackend();

        backend.Store("service-a", "key", "value-a"u8.ToArray(), "label");
        backend.Store("service-b", "key", "value-b"u8.ToArray(), "label");

        backend.Retrieve("service-a", "key").ShouldBe("value-a"u8.ToArray());
        backend.Retrieve("service-b", "key").ShouldBe("value-b"u8.ToArray());
    }

    [TestMethod]
    public void Retrieve_ReturnsCopy_CallerCannotMutateStored()
    {
        var backend = new InMemoryBackend();
        backend.Store("service", "key", "original"u8.ToArray(), "label");

        var retrieved = backend.Retrieve("service", "key")!;
        retrieved[0] = (byte)'X';

        // The stored value is unaffected by mutating the returned copy.
        backend.Retrieve("service", "key").ShouldBe("original"u8.ToArray());
    }

    [TestMethod]
    public void Store_CopiesInput_CallerCanZeroSource()
    {
        var backend = new InMemoryBackend();
        var value = "secret"u8.ToArray();

        backend.Store("service", "key", value, "label");
        Array.Clear(value);

        backend.Retrieve("service", "key").ShouldBe("secret"u8.ToArray());
    }

    [TestMethod]
    public void IsAvailable_AlwaysTrue()
    {
        new InMemoryBackend().IsAvailable.ShouldBeTrue();
    }

    [TestMethod]
    public void Store_EmptyValue_RoundTrips()
    {
        var backend = new InMemoryBackend();

        backend.Store("service", "key", [], "label");

        backend.Retrieve("service", "key").ShouldBe([]);
    }
}
