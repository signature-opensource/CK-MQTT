using CK.MQTT.Client.Tests.Helpers;
using NUnit.Framework;
using Shouldly;
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using static CK.Testing.MonitorTestHelper;

namespace CK.MQTT.Client.Tests;

public class Utf8StringTests
{
    static readonly int[] _invalidCodePoints =
    {
        // Null character [MQTT-1.5.3-2]
        0x0000,
        // C0 control characters [MQTT-1.5.3-3]
        0x0001, 0x0009, 0x000A, 0x000D, 0x001F,
        // C1 control characters and DEL [MQTT-1.5.3-3]
        0x007F, 0x0080, 0x008F, 0x009F,
        // BMP noncharacters [MQTT-1.5.4-1]
        0xFDD0, 0xFDDF, 0xFDEF, 0xFFFE, 0xFFFF,
        // Supplementary plane noncharacters (U+1FFFE..U+10FFFF)
        0x1FFFE, 0x1FFFF, 0x2FFFE, 0x2FFFF, 0xEFFFE, 0xEFFFF, 0x10FFFE, 0x10FFFF
    };

    [TestCase( "" )]
    [TestCase( "sensors/temperature" )]
    [TestCase( "café/π/中文" )]
    [TestCase( "emoji/😀/🚀" )]
    [TestCase( "\uFEFFpreserve-bom\uFEFF" )]
    public void valid_utf8_strings_roundtrip_with_exact_byte_length( string input )
    {
        uint expectedTotalSize = input.MQTTSize();
        byte[] buffer = new byte[expectedTotalSize];

        Span<byte> remaining = buffer.AsSpan().WriteMQTTString( input );
        remaining.Length.ShouldBe( 0 );
        BinaryPrimitives.ReadUInt16BigEndian( buffer ).ShouldBe( (ushort)Encoding.UTF8.GetByteCount( input ) );

        SequenceReader<byte> reader = new( new ReadOnlySequence<byte>( buffer ) );
        reader.TryReadMQTTString( out string? parsed ).ShouldBeTrue();
        parsed.ShouldBe( input );
    }

    [TestCaseSource( nameof( _invalidCodePoints ) )]
    public void invalid_unicode_codepoints_are_rejected_on_serialization_and_parsing( int codePoint )
    {
        string invalid = char.ConvertFromUtf32( codePoint );
        byte[] buf = new byte[16];

        Should.Throw<ArgumentException>( () => MQTTBinaryWriter.ThrowIfInvalidMQTTString( invalid ) );
        Should.Throw<ArgumentException>( () => buf.AsSpan().WriteMQTTString( invalid ) );

        byte[] utf8Bytes = Encoding.UTF8.GetBytes( invalid );
        byte[] rawPacket = new byte[2 + utf8Bytes.Length];
        BinaryPrimitives.WriteUInt16BigEndian( rawPacket, (ushort)utf8Bytes.Length );
        utf8Bytes.CopyTo( rawPacket, 2 );

        Should.Throw<ProtocolViolationException>( () =>
        {
            SequenceReader<byte> reader = new( new ReadOnlySequence<byte>( rawPacket ) );
            reader.TryReadMQTTString( out _ );
        } );
    }

    [TestCase( "\uD800" )]
    [TestCase( "\uDFFF" )]
    [TestCase( "topic/\uD83D/broken" )]
    [TestCase( "topic/\uDE00/broken" )]
    public void unpaired_utf16_surrogates_are_rejected_on_serialization( string invalidSurrogate )
    {
        byte[] buf = new byte[32];
        Should.Throw<ArgumentException>( () => MQTTBinaryWriter.ThrowIfInvalidMQTTString( invalidSurrogate ) );
        Should.Throw<ArgumentException>( () => buf.AsSpan().WriteMQTTString( invalidSurrogate ) );
    }

    [TestCase( "EDA080" )] // CESU-8 lone high surrogate U+D800 [MQTT-1.5.3-1]
    [TestCase( "EDBFBF" )] // CESU-8 lone low surrogate U+DFFF [MQTT-1.5.3-1]
    [TestCase( "C080" )]   // Overlong NUL
    [TestCase( "C0AF" )]   // Overlong '/'
    [TestCase( "80" )]     // Lone continuation byte
    [TestCase( "E282" )]   // Truncated 3-byte sequence
    [TestCase( "FF" )]     // Invalid UTF-8 byte 0xFF
    public void ill_formed_utf8_bytes_are_rejected_on_parsing( string hexPayload )
    {
        byte[] rawUtf8 = Convert.FromHexString( hexPayload );
        byte[] framed = new byte[2 + rawUtf8.Length];
        BinaryPrimitives.WriteUInt16BigEndian( framed, (ushort)rawUtf8.Length );
        rawUtf8.CopyTo( framed, 2 );

        Should.Throw<ProtocolViolationException>( () =>
        {
            SequenceReader<byte> reader = new( new ReadOnlySequence<byte>( framed ) );
            reader.TryReadMQTTString( out _ );
        } );
    }

    [Test]
    public void string_exceeding_65535_utf8_bytes_is_rejected_even_when_char_count_fits()
    {
        // 32,768 2-byte UTF-8 characters = 32,768 UTF-16 chars (< 65,535), but 65,536 UTF-8 bytes (> 65,535).
        string multiByteOverflow = new( 'é', 32_768 );
        Should.Throw<ArgumentException>( () => MQTTBinaryWriter.ThrowIfInvalidMQTTString( multiByteOverflow ) );
    }

    [Test]
    public async Task incoming_publish_with_ill_formed_utf8_topic_closes_connection_with_protocol_error_Async()
    {
        var replayer = new PacketReplayer( "Default" );
        var client = replayer.CreateMQTT3Client( TestConfigs.DefaultTestConfig( replayer ) );
        await replayer.ConnectClientAsync( TestHelper.Monitor, client );

        // QoS 0 PUBLISH (0x30), Remaining Length 5, Topic Length 3, CESU-8 surrogate U+D800 (ED A0 80)
        await replayer.SendToClientAsync( TestHelper.Monitor, "30050003EDA080" );
        await replayer.ShouldContainEventAsync<LoopBackBase.ClosedChannel>();
        (await replayer.ShouldContainEventAsync<MQTTMessageSink.UnattendedDisconnect>())
            .Reason.ShouldBe( DisconnectReason.ProtocolError );
    }
}
