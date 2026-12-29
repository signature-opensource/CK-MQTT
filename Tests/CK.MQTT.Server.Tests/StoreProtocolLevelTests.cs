using CK.MQTT.Client;
using CK.MQTT.Packets;
using CK.MQTT.Stores;
using NUnit.Framework;
using Shouldly;
using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

namespace CK.MQTT.Server.Tests;

public class StoreProtocolLevelTests
{
    [Test]
    public async Task memory_store_factory_revives_session_when_protocol_level_matches_Async()
    {
        var config = new MQTT3ClientConfiguration();
        var factory = new MemoryStoreFactory();

        var (local1, remote1) = await factory.CreateAsync( ProtocolConfiguration.MQTT3, config, "client-1", resetStore: false, CancellationToken.None );
        local1.ProtocolLevel.ShouldBe( ProtocolLevel.MQTT3 );
        remote1.ProtocolLevel.ShouldBe( ProtocolLevel.MQTT3 );
        local1.IsRevivedSession.ShouldBeFalse();
        remote1.IsRevivedSession.ShouldBeFalse();

        await remote1.StoreIdAsync( 42 );
        remote1.Empty.ShouldBeFalse();

        var (local2, remote2) = await factory.CreateAsync( ProtocolConfiguration.MQTT3, config, "client-1", resetStore: false, CancellationToken.None );
        local2.ShouldBeSameAs( local1 );
        remote2.ShouldBeSameAs( remote1 );
        local2.IsRevivedSession.ShouldBeTrue();
        remote2.IsRevivedSession.ShouldBeTrue();
        remote2.Empty.ShouldBeFalse();
    }

    [Test]
    public async Task memory_store_factory_resets_store_when_protocol_level_changes_Async()
    {
        var config = new MQTT3ClientConfiguration();
        var factory = new MemoryStoreFactory();

        var (localV3, remoteV3) = await factory.CreateAsync( ProtocolConfiguration.MQTT3, config, "client-2", resetStore: false, CancellationToken.None );
        await remoteV3.StoreIdAsync( 7 );
        _ = await localV3.StoreMessageAsync( new OutgoingSubscribe( new[] { new Subscription( "sensors/temp", QualityOfService.AtLeastOnce ) } ), QualityOfService.AtLeastOnce );

        var (localV5, remoteV5) = await factory.CreateAsync( ProtocolConfiguration.MQTT5, config, "client-2", resetStore: false, CancellationToken.None );
        localV5.ShouldNotBeSameAs( localV3 );
        remoteV5.ShouldNotBeSameAs( remoteV3 );
        localV5.ProtocolLevel.ShouldBe( ProtocolLevel.MQTT5 );
        remoteV5.ProtocolLevel.ShouldBe( ProtocolLevel.MQTT5 );
        localV5.IsRevivedSession.ShouldBeFalse();
        remoteV5.IsRevivedSession.ShouldBeFalse();
        remoteV5.Empty.ShouldBeTrue();
        var (packetToResend, _) = await localV5.GetPacketToResendAsync();
        packetToResend.ShouldBeNull();
    }

    [Test]
    public async Task low_level_client_resets_stores_and_forces_clean_session_when_protocol_level_changes_Async()
    {
        var config = new MQTT3ClientConfiguration { KeepAliveSeconds = 0, WaitTimeoutMilliseconds = 5000 };
        var localStore = new MemoryPacketStore( ProtocolConfiguration.MQTT3, config, ushort.MaxValue )
        {
            IsRevivedSession = true
        };
        var remoteStore = new MemoryPacketIdStore( ProtocolLevel.MQTT3 )
        {
            IsRevivedSession = true
        };
        await remoteStore.StoreIdAsync( 99 );
        _ = await localStore.StoreMessageAsync( new OutgoingSubscribe( new[] { new Subscription( "demo/topic", QualityOfService.AtLeastOnce ) } ), QualityOfService.AtLeastOnce );

        using var channel = new InMemoryHandshakeChannel( new byte[] { 0x20, 0x03, 0x00, 0x00, 0x00 } );
        var sink = new DefaultClientMessageSink( _ => { } );
        await using var client = new LowLevelMQTTClient( ProtocolConfiguration.MQTT5, config, sink, channel, remoteStore, localStore );

        ConnectResult result = await client.ConnectAsync( cleanSession: false );
        result.Error.ShouldBe( ConnectError.None );
        localStore.ProtocolLevel.ShouldBe( ProtocolLevel.MQTT5 );
        remoteStore.ProtocolLevel.ShouldBe( ProtocolLevel.MQTT5 );
        localStore.IsRevivedSession.ShouldBeFalse();
        remoteStore.IsRevivedSession.ShouldBeFalse();
        remoteStore.Empty.ShouldBeTrue();
        var (packetToResend, _) = await localStore.GetPacketToResendAsync();
        packetToResend.ShouldBeNull();

        // Verify the sent CONNECT packet used protocol level 5 (0x05) and CleanStart flag (bit 1 = 0x02).
        byte[] sentConnect = await channel.ReadSentBytesAsync();
        sentConnect[0].ShouldBe( (byte)0x10 );
        // Variable header: 0x00 0x04 'M' 'Q' 'T' 'T' <level=0x05> <connectFlags>
        int mqttHeaderIdx = FindAsciiMqtt( sentConnect );
        mqttHeaderIdx.ShouldBeGreaterThanOrEqualTo( 0 );
        sentConnect[mqttHeaderIdx + 4].ShouldBe( (byte)ProtocolLevel.MQTT5 );
        (sentConnect[mqttHeaderIdx + 5] & 0x02).ShouldBe( 0x02 );

        channel.CompleteIncoming();
        await client.DisconnectAsync( clearSession: false );
    }

    static int FindAsciiMqtt( ReadOnlySpan<byte> buffer )
    {
        ReadOnlySpan<byte> needle = "MQTT"u8;
        return buffer.IndexOf( needle );
    }

    sealed class InMemoryHandshakeChannel : IMQTTChannel
    {
        readonly Pipe _clientToServer = new();
        readonly Pipe _serverToClient = new();
        readonly byte[] _connAckBytes;

        public InMemoryHandshakeChannel( byte[] connAckBytes )
        {
            _connAckBytes = connAckBytes;
            DuplexPipe = new DuplexPipePair( _serverToClient.Reader, _clientToServer.Writer );
        }

        public bool IsConnected { get; private set; }
        public IDuplexPipe? DuplexPipe { get; }

        public async ValueTask StartAsync( CancellationToken cancellationToken )
        {
            IsConnected = true;
            await _serverToClient.Writer.WriteAsync( _connAckBytes, cancellationToken );
            await _serverToClient.Writer.FlushAsync( cancellationToken );
        }

        public void CompleteIncoming() => _serverToClient.Writer.Complete();

        public ValueTask CloseAsync( DisconnectReason reason )
        {
            IsConnected = false;
            _serverToClient.Writer.Complete();
            _clientToServer.Writer.Complete();
            return default;
        }

        public async Task<byte[]> ReadSentBytesAsync()
        {
            ReadResult read = await _clientToServer.Reader.ReadAsync();
            byte[] data = new byte[read.Buffer.Length];
            int offset = 0;
            foreach( ReadOnlyMemory<byte> segment in read.Buffer )
            {
                segment.CopyTo( data.AsMemory( offset ) );
                offset += segment.Length;
            }
            _clientToServer.Reader.AdvanceTo( read.Buffer.End );
            return data;
        }

        public void Dispose()
        {
            _serverToClient.Writer.Complete();
            _clientToServer.Writer.Complete();
        }

        sealed class DuplexPipePair( PipeReader input, PipeWriter output ) : IDuplexPipe
        {
            public PipeReader Input { get; } = input;
            public PipeWriter Output { get; } = output;
        }
    }
}
