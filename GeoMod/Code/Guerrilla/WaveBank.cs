using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>A wave's samples: 16 bits, its channels' by turns.</summary>
public sealed record Wave( short[] Samples, int Channels, int Rate );

/// <summary>One of Guerrilla's wave banks (.xwb_pc: XACT's "WBND", version 44). Only the waves asked for are read: some banks are hundreds of megabytes.</summary>
/// <remarks>
/// Five segments (where, how long) from +12: the bank, the waves' entries, seek tables, names, the waves' data. Bank: wave count +4, an entry's size +72.
/// Entry: format +4 (kind 2 bits, channels 3, rate 18, block 8, 16-bit 1), data's place +8 and length +12,
/// loop's start +16 and length +20: that is always the whole wave, without what its last block has too many.
/// </remarks>
public sealed class WaveBank
{
	const uint Magic = 0x444E4257;
	const int HeaderSize = 52, BankSize = 76;

	readonly Archive _archive;
	readonly ArchiveFile _file;
	readonly byte[] _entries;
	readonly int _entrySize, _data;

	public int Count { get; }

	public WaveBank( Archive archive, ArchiveFile file )
	{
		(_archive, _file) = (archive, file);
		var header = archive.Read( file, 0, HeaderSize );
		if ( Bytes.U32( header, 0 ) != Magic ) throw new InvalidDataException( "not a wave bank" );
		var bank = archive.Read( file, Bytes.I32( header, 12 ), BankSize );
		Count = Bytes.I32( bank, 4 );
		_entrySize = Bytes.I32( bank, 72 );
		_data = Bytes.I32( header, 44 );
		if ( Count < 0 || Count > 65536 || _entrySize is < 24 or > 64 ) throw new InvalidDataException( $"{Count} waves of {_entrySize} bytes" );
		_entries = archive.Read( file, Bytes.I32( header, 20 ), Count * _entrySize );
	}

	public Wave Read( int number )
	{
		if ( number < 0 || number >= Count ) throw new InvalidDataException( $"wave {number} of {Count}" );
		int e = number * _entrySize;
		uint format = Bytes.U32( _entries, e + 4 );
		int kind = (int)(format & 3), channels = (int)(format >> 2 & 7), rate = (int)(format >> 5 & 0x3FFFF), block = (int)(format >> 23 & 0xFF);
		long end = ((long)Bytes.I32( _entries, e + 16 ) + Bytes.I32( _entries, e + 20 )) * channels;
		if ( channels is < 1 or > 2 ) throw new InvalidDataException( $"{channels} channels" );
		var data = _archive.Read( _file, _data + Bytes.I32( _entries, e + 8 ), Bytes.I32( _entries, e + 12 ) );
		var samples = kind switch
		{
			0 => Pcm( data, format >> 31 != 0 ),
			2 => Adpcm.Decode( data, channels, (block + 22) * channels ),
			_ => throw new InvalidDataException( $"waves of kind {kind}" )
		};
		if ( end > 0 && end < samples.Length ) Array.Resize( ref samples, (int)end );
		return new Wave( samples, channels, rate );
	}

	static short[] Pcm( byte[] data, bool wide )
	{
		var samples = new short[wide ? data.Length / 2 : data.Length];
		for ( int n = 0; n < samples.Length; n++ ) samples[n] = wide ? Bytes.I16( data, n * 2 ) : (short)((data[n] - 128) << 8);
		return samples;
	}
}

/// <summary>Microsoft's ADPCM: each block starts with every channel's predictor, step and first two samples; then 4 bits a sample.</summary>
public static class Adpcm
{
	static readonly int[] s_first = { 256, 512, 0, 192, 240, 460, 392 }, s_second = { 0, -256, 0, 64, 0, -208, -232 };
	static readonly int[] s_adapt = { 230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230 };

	public static short[] Decode( byte[] data, int channels, int block )
	{
		int header = 7 * channels, frames = 2 + (block - header) * 2 / channels, blocks = data.Length / block;
		var samples = new short[blocks * frames * channels];
		var predictor = new int[channels];
		var step = new int[channels];
		var last = new int[channels];
		var before = new int[channels];
		int to = 0;
		for ( int b = 0; b < blocks; b++ )
		{
			int at = b * block;
			for ( int c = 0; c < channels; c++ )
			{
				predictor[c] = Math.Min( (int)data[at + c], s_first.Length - 1 );
				step[c] = Bytes.I16( data, at + channels + c * 2 );
				last[c] = Bytes.I16( data, at + channels * 3 + c * 2 );
				before[c] = Bytes.I16( data, at + channels * 5 + c * 2 );
			}
			for ( int c = 0; c < channels; c++ ) samples[to++] = (short)before[c];
			for ( int c = 0; c < channels; c++ ) samples[to++] = (short)last[c];
			for ( int n = header * 2; n < block * 2; n++ )
			{
				int c = n % channels, four = n % 2 == 0 ? data[at + n / 2] >> 4 : data[at + n / 2] & 15;
				int sample = (last[c] * s_first[predictor[c]] + before[c] * s_second[predictor[c]]) / 256 + (four >= 8 ? four - 16 : four) * step[c];
				sample = Math.Clamp( sample, short.MinValue, short.MaxValue );
				samples[to++] = (short)sample;
				before[c] = last[c];
				last[c] = sample;
				step[c] = Math.Max( 16, s_adapt[four] * step[c] / 256 );
			}
		}
		return samples;
	}
}
