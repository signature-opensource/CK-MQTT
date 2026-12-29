using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;

namespace CK.MQTT;

/// <summary>
/// Simple helper class on <see cref="SequenceReader{T}"/>.
/// I expect that a more efficient/less buggy version of these functions will be part of SequenceReader API someday.
/// </summary>
public static class SequenceReaderExtensions
{
    static readonly UTF8Encoding _strictUtf8 = new( encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true );

    /// <summary>
    /// <see cref="SequenceReaderExtensions.TryReadBigEndian(ref SequenceReader{byte}, out short)"/> but casted to <see cref="ushort"/>
    /// </summary>
    /// <param name="sequenceReader"></param>
    /// <param name="value"></param>
    /// <returns></returns>
    public static bool TryReadBigEndian( this ref SequenceReader<byte> sequenceReader, out ushort value )
    {
        bool status = sequenceReader.TryReadBigEndian( out short toCast );
        value = (ushort)toCast;
        return status;
    }

    public static bool TryReadBigEndian( this ref SequenceReader<byte> sequenceReader, out uint value )
    {
        bool status = sequenceReader.TryReadBigEndian( out int toCast );
        value = (uint)toCast;
        return status;
    }

    public static bool TryReadUtf8String( ref this SequenceReader<byte> reader, int length, [NotNullWhen( true )] out string? value )
    {
        var unreadSeq = reader.UnreadSequence;
        if( unreadSeq.Length < length )
        {
            value = null;
            return false;
        }
        unreadSeq = unreadSeq.Slice( 0, length );
        string decoded;
        try
        {
            decoded = _strictUtf8.GetString( in unreadSeq );
        }
        catch( DecoderFallbackException )
        {
            throw new ProtocolViolationException( "MQTT string contains ill-formed UTF-8 bytes." );
        }

        if( MQTTBinaryWriter.ContainsInvalidMQTTCodePoint( decoded.AsSpan() ) )
        {
            throw new ProtocolViolationException( "MQTT string contains forbidden Unicode code points." );
        }

        value = decoded;
        reader.Advance( length );
        return true;
    }
}
