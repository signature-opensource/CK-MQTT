using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace CK.MQTT;

/// <summary>
/// Various extension methods that help serializing MQTT values on a <see cref="Span{T}"/>.
/// </summary>
public static class MQTTBinaryWriter
{
    /// <summary>
    /// Write the packet length.
    /// </summary>
    /// <param name="buffer">The buffer to write in.</param>
    /// <param name="packetLength">The length of the packet to write.</param>
    /// <returns>The <paramref name="buffer"/> but sliced after the writtens bytes (at least 1 byte, up to 5 bytes).</returns>
    public static Span<byte> WriteVariableByteInteger( this Span<byte> buffer, uint packetLength )
    {
        // Write out an int 7 bits at a time.  The high bit of the byte,
        // when on, tells reader to continue reading more bytes.
        int i = 0;
        while( packetLength >= 0x80 )
        {
            buffer[i++] = (byte)(packetLength | 0x80);
            packetLength >>= 7;
        }
        buffer[i] = (byte)packetLength;
        return buffer[(i + 1)..];
    }

    internal static bool ContainsInvalidMQTTCodePoint( ReadOnlySpan<char> chars )
    {
        while( !chars.IsEmpty )
        {
            OperationStatus status = Rune.DecodeFromUtf16( chars, out Rune rune, out int charsConsumed );
            if( status != OperationStatus.Done || IsInvalidMQTTRune( rune.Value ) )
            {
                return true;
            }
            chars = chars[charsConsumed..];
        }
        return false;
    }

    static bool IsInvalidMQTTRune( int codePoint )
        => codePoint <= 0x001F
           || (codePoint >= 0x007F && codePoint <= 0x009F)
           || (codePoint >= 0xFDD0 && codePoint <= 0xFDEF)
           || (codePoint & 0xFFFE) == 0xFFFE;

    static bool StringTooLong( string str, out int utf8ByteCount )
    {
        if( ContainsInvalidMQTTCodePoint( str.AsSpan() ) )
        {
            utf8ByteCount = 0;
            throw new ArgumentException( "The string contain invalid chars." );
        }
        utf8ByteCount = Encoding.UTF8.GetByteCount( str );
        return utf8ByteCount > ushort.MaxValue;
    }

    [MethodImpl( MethodImplOptions.NoInlining )]
    public static void ThrowIfInvalidMQTTString( string str )
    {
        _ = ValidateAndGetUtf8ByteCount( str );
    }

    static int ValidateAndGetUtf8ByteCount( string str )
    {
        if( StringTooLong( str, out int utf8ByteCount ) )
        {
            throw new ArgumentException( "Serializing a string that is longer than 65535 UTF-8 bytes." );
        }
        return utf8ByteCount;
    }

    /// <summary>
    /// Write a mqtt string.
    /// </summary>
    /// <param name="buffer">The buffer to write in.</param>
    /// <param name="str">The string to write.</param>
    /// <returns>The <paramref name="buffer"/> but sliced after the writtens bytes (2+ the number of bytes in the string).</returns>
    public static Span<byte> WriteMQTTString( this Span<byte> buffer, string str )
    {
        int utf8ByteCount = ValidateAndGetUtf8ByteCount( str );
        BinaryPrimitives.WriteUInt16BigEndian( buffer, (ushort)utf8ByteCount ); // Write the UTF-8 byte length.
        buffer = buffer[2..]; // slice out the uint16.
        if( utf8ByteCount == 0 ) return buffer; // if the string is empty, simply return the remaining buffer.
        int copyAmount = Encoding.UTF8.GetBytes( str.AsSpan(), buffer ); // mqtt string are utf8. http://docs.oasis-open.org/mqtt/mqtt/v3.1.1/errata01/os/mqtt-v3.1.1-errata01-os-complete.html#_UTF-8_encoded_strings_
        return buffer[copyAmount..]; // slice out what we written.
    }

    public static Span<byte> WriteBinaryData( this Span<byte> span, ReadOnlyMemory<byte> memory )
    {
        if( memory.Length > ushort.MaxValue ) throw new ArgumentException( $"Binary Data size should not exceed {ushort.MaxValue} bytes." );
        BinaryPrimitives.WriteUInt16BigEndian( span, (ushort)memory.Length );
        memory.Span.CopyTo( span.Slice( 4 ) );
        return span[memory.Length..];
    }
}
