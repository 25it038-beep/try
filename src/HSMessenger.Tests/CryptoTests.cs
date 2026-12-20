using System.Security.Cryptography;
using FluentAssertions;
using HSMessenger.Shared.Crypto;
using HSMessenger.Shared.Protocol;
using HSMessenger.Shared.Session;
using Xunit;

namespace HSMessenger.Tests;

public class KeyPairTests
{
    [Fact]
    public void CreateNew_GeneratesValidKeyPair()
    {
        var keyPair = new KeyPair();
        
        keyPair.PublicKey.Should().NotBeNullOrEmpty();
        keyPair.Fingerprint.Should().NotBeNullOrEmpty();
        keyPair.Fingerprint.Length.Should().Be(64); // SHA-256 hex
    }

    [Fact]
    public void CreateFromPrivateKey_RestoresKeyPair()
    {
        var original = new KeyPair();
        var privateKey = original.ExportPrivateKey();
        
        var restored = new KeyPair(privateKey);
        
        restored.PublicKey.Should().Equal(original.PublicKey);
        restored.Fingerprint.Should().Be(original.Fingerprint);
    }

    [Fact]
    public void CreateFromPublicKey_CreatesPublicOnlyKeyPair()
    {
        var original = new KeyPair();
        var publicOnly = KeyPair.FromPublicKey(original.PublicKey);
        
        publicOnly.PublicKey.Should().Equal(original.PublicKey);
        publicOnly.Fingerprint.Should().Be(original.Fingerprint);
        
        // Should not have private key
        var act = () => publicOnly.ExportPrivateKey();
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void DeriveSharedSecret_ProducesSameSecret()
    {
        var alice = new KeyPair();
        var bob = new KeyPair();
        
        var aliceSecret = alice.DeriveSharedSecret(bob.PublicKey);
        var bobSecret = bob.DeriveSharedSecret(alice.PublicKey);
        
        aliceSecret.Should().Equal(bobSecret);
        aliceSecret.Length.Should().Be(32); // P-256 shared secret is 32 bytes
    }

    [Fact]
    public void SignAndVerify_WorksCorrectly()
    {
        var keyPair = new KeyPair();
        var data = "test message"u8.ToArray();
        
        var signature = keyPair.SignData(data);
        var isValid = keyPair.VerifySignature(data, signature);
        
        isValid.Should().BeTrue();
    }

    [Fact]
    public void Verify_FailsForTamperedData()
    {
        var keyPair = new KeyPair();
        var data = "test message"u8.ToArray();
        var tamperedData = "tampered message"u8.ToArray();
        
        var signature = keyPair.SignData(data);
        var isValid = keyPair.VerifySignature(tamperedData, signature);
        
        isValid.Should().BeFalse();
    }

    [Fact]
    public void Fingerprint_IsDeterministic()
    {
        var keyPair = new KeyPair();
        var fingerprint1 = keyPair.Fingerprint;
        var fingerprint2 = KeyPair.ComputeFingerprint(keyPair.PublicKey);
        
        fingerprint1.Should().Be(fingerprint2);
        fingerprint1.Should().Be(KeyPair.ComputeFingerprint(keyPair.PublicKey));
    }
}

public class AesGcmEncryptionTests
{
    [Fact]
    public void EncryptDecrypt_RoundTrip()
    {
        var key = AesGcmEncryption.GenerateKey();
        var nonce = AesGcmEncryption.GenerateNonce();
        var plaintext = "Hello, World!"u8.ToArray();
        var associatedData = "associated"u8.ToArray();
        
        var ciphertext = AesGcmEncryption.Encrypt(plaintext, key, nonce, associatedData);
        var decrypted = AesGcmEncryption.Decrypt(ciphertext, key, nonce, associatedData);
        
        decrypted.Should().Equal(plaintext);
    }

    [Fact]
    public void EncryptDecrypt_WithoutAssociatedData()
    {
        var key = AesGcmEncryption.GenerateKey();
        var nonce = AesGcmEncryption.GenerateNonce();
        var plaintext = "Hello, World!"u8.ToArray();
        
        var ciphertext = AesGcmEncryption.Encrypt(plaintext, key, nonce);
        var decrypted = AesGcmEncryption.Decrypt(ciphertext, key, nonce);
        
        decrypted.Should().Equal(plaintext);
    }

    [Fact]
    public void Decrypt_FailsWithWrongKey()
    {
        var key1 = AesGcmEncryption.GenerateKey();
        var key2 = AesGcmEncryption.GenerateKey();
        var nonce = AesGcmEncryption.GenerateNonce();
        var plaintext = "Hello"u8.ToArray();
        
        var ciphertext = AesGcmEncryption.Encrypt(plaintext, key1, nonce);
        
        var act = () => AesGcmEncryption.Decrypt(ciphertext, key2, nonce);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_FailsWithWrongNonce()
    {
        var key = AesGcmEncryption.GenerateKey();
        var nonce1 = AesGcmEncryption.GenerateNonce();
        var nonce2 = AesGcmEncryption.GenerateNonce();
        var plaintext = "Hello"u8.ToArray();
        
        var ciphertext = AesGcmEncryption.Encrypt(plaintext, key, nonce1);
        
        var act = () => AesGcmEncryption.Decrypt(ciphertext, key, nonce2);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_FailsWithTamperedCiphertext()
    {
        var key = AesGcmEncryption.GenerateKey();
        var nonce = AesGcmEncryption.GenerateNonce();
        var plaintext = "Hello"u8.ToArray();
        
        var ciphertext = AesGcmEncryption.Encrypt(plaintext, key, nonce);
        ciphertext[0] ^= 0xFF; // Tamper
        
        var act = () => AesGcmEncryption.Decrypt(ciphertext, key, nonce);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void GenerateNonce_ProducesUniqueValues()
    {
        var nonces = new HashSet<string>();
        
        for (int i = 0; i < 1000; i++)
        {
            var nonce = AesGcmEncryption.GenerateNonce();
            var hex = Convert.ToHexString(nonce);
            nonces.Add(hex);
        }
        
        nonces.Count.Should().Be(1000);
    }
}

public class ReplayProtectionTests
{
    [Fact]
    public void IsReplay_DetectsDuplicate()
    {
        var rp = new ReplayProtection();
        var messageId = "msg-1";
        
        rp.IsReplay(messageId).Should().BeFalse(); // First time
        rp.IsReplay(messageId).Should().BeTrue();  // Replay
    }

    [Fact]
    public void IsReplay_AllowsAfterCleanup()
    {
        var rp = new ReplayProtection(10); // Small window
        var messageId = "msg-1";
        
        rp.IsReplay(messageId).Should().BeFalse();
        
        // Fill window
        for (int i = 0; i < 15; i++)
        {
            rp.IsReplay($"msg-{i}");
        }
        
        // Old message should be allowed again (cleanup happens)
        // Note: This depends on timing, so we just verify it doesn't crash
        rp.IsReplay(messageId).Should().BeFalse(); // Cleaned up, treated as new
    }

    [Fact]
    public void RecordSent_TracksMessages()
    {
        var rp = new ReplayProtection();
        var messageId = "sent-1";
        
        rp.HasSent(messageId).Should().BeFalse();
        rp.RecordSent(messageId);
        rp.HasSent(messageId).Should().BeTrue();
    }
}

public class ProtocolFrameTests
{
    [Fact]
    public void SerializeDeserialize_RoundTrip()
    {
        var frame = new ProtocolFrame
        {
            Version = 1,
            Flags = 0,
            MessageType = MessageType.TextMessage,
            MessageId = Guid.NewGuid(),
            Payload = "test payload"u8.ToArray()
        };
        
        var bytes = frame.ToBytes();
        var parsed = ProtocolFrame.FromBytes(bytes);
        
        parsed.Should().NotBeNull();
        parsed!.Version.Should().Be(frame.Version);
        parsed.Flags.Should().Be(frame.Flags);
        parsed.MessageType.Should().Be(frame.MessageType);
        parsed.MessageId.Should().Be(frame.MessageId);
        parsed.Payload.Should().Equal(frame.Payload);
    }

    [Fact]
    public void FromBytes_ReturnsNullForInvalidMagic()
    {
        var invalidBytes = new byte[ProtocolFrame.HEADER_SIZE];
        // Don't set magic bytes
        
        var parsed = ProtocolFrame.FromBytes(invalidBytes);
        parsed.Should().BeNull();
    }

    [Fact]
    public void FromBytes_ReturnsNullForTooShort()
    {
        var shortBytes = new byte[10];
        var parsed = ProtocolFrame.FromBytes(shortBytes);
        parsed.Should().BeNull();
    }
}

public class PayloadSerializerTests
{
    [Fact]
    public void SerializeDeserialize_TextMessage()
    {
        var payload = new TextMessagePayload
        {
            Content = "Hello, World!",
            Timestamp = DateTimeOffset.UtcNow
        };
        
        var bytes = PayloadSerializer.Serialize(payload);
        var deserialized = PayloadSerializer.Deserialize(bytes, MessageType.TextMessage);
        
        deserialized.Should().NotBeNull();
        deserialized.Should().BeOfType<TextMessagePayload>();
        ((TextMessagePayload)deserialized!).Content.Should().Be(payload.Content);
    }

    [Fact]
    public void SerializeDeserialize_HelloPayload()
    {
        var payload = new HelloPayload
        {
            DeviceName = "TestDevice",
            DeviceType = "Windows",
            PermanentFingerprint = "abcdef123456",
            SessionPublicKey = new byte[65],
            SupportedTransports = new[] { TransportType.LocalTcp, TransportType.RenderWebSocket },
            ProtocolVersion = 1
        };
        
        var bytes = PayloadSerializer.Serialize(payload);
        var deserialized = PayloadSerializer.Deserialize(bytes, MessageType.Hello);
        
        deserialized.Should().NotBeNull();
        deserialized.Should().BeOfType<HelloPayload>();
        ((HelloPayload)deserialized!).DeviceName.Should().Be("TestDevice");
    }

    [Fact]
    public void SerializeDeserialize_FileOffer()
    {
        var payload = new FileOfferPayload
        {
            FileName = "test.pdf",
            FileSize = 1024,
            MimeType = "application/pdf",
            FileHash = "sha256hash",
            EncryptionKey = new byte[32],
            FileKeyNonce = new byte[12]
        };
        
        var bytes = PayloadSerializer.Serialize(payload);
        var deserialized = PayloadSerializer.Deserialize(bytes, MessageType.FileOffer);
        
        deserialized.Should().NotBeNull();
        deserialized.Should().BeOfType<FileOfferPayload>();
        ((FileOfferPayload)deserialized!).FileName.Should().Be("test.pdf");
    }
}

public class SessionManagerTests
{
    [Fact]
    public void CreateSession_ReturnsNewSession()
    {
        var manager = new SessionManager();
        var session = manager.CreateSession("fingerprint1", TransportType.LocalTcp, true);
        
        session.Should().NotBeNull();
        session.RemoteFingerprint.Should().Be("fingerprint1");
        session.Transport.Should().Be(TransportType.LocalTcp);
        session.IsInitiator.Should().BeTrue();
    }

    [Fact]
    public void GetSession_ReturnsExistingSession()
    {
        var manager = new SessionManager();
        var session1 = manager.CreateSession("fingerprint1", TransportType.LocalTcp, true);
        var session2 = manager.GetSession("fingerprint1", TransportType.LocalTcp);
        
        session2.Should().BeSameAs(session1);
    }

    [Fact]
    public void GetSession_ReturnsNullForDifferentTransport()
    {
        var manager = new SessionManager();
        manager.CreateSession("fingerprint1", TransportType.LocalTcp, true);
        var session = manager.GetSession("fingerprint1", TransportType.RenderWebSocket);
        
        session.Should().BeNull();
    }

    [Fact]
    public void RemoveSession_DisposesAndRemoves()
    {
        var manager = new SessionManager();
        var session = manager.CreateSession("fingerprint1", TransportType.LocalTcp, true);
        
        manager.RemoveSession("fingerprint1", TransportType.LocalTcp);
        manager.GetSession("fingerprint1", TransportType.LocalTcp).Should().BeNull();
    }
}