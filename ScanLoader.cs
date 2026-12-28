using System.Buffers.Binary;

namespace Suantou.DynamicMaps;
public sealed partial class Plugin
{
    private static string TexturePath(string name) =>
        Path.Combine(assets, IsAtlasTextureName(name) && name.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase) ? name : name+".png");

    // Check JPEG segment bounds and the SOF header without decoding a complete atlas on startup.
    private static (int Width,int Height) ScanSize(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length is < 12 or > 33554432 || stream.ReadByte()!=255 || stream.ReadByte()!=216)
            throw new InvalidDataException("Invalid JPEG: "+path);
        Span<byte> field=stackalloc byte[2];
        while(stream.Position<stream.Length && stream.Position<1048576){
            if(stream.ReadByte()!=255)break;
            int marker;
            do { marker=stream.ReadByte(); } while(marker==255);
            if(marker is < 1 or 0xd9 or 0xda)break;
            stream.ReadExactly(field);
            int length=BinaryPrimitives.ReadUInt16BigEndian(field)-2;
            if(length<0 || length>stream.Length-stream.Position)break;
            if(marker is 0xc0 or 0xc2){
                if(length<9 || stream.ReadByte()!=8)break;
                stream.ReadExactly(field);
                int h=BinaryPrimitives.ReadUInt16BigEndian(field);
                stream.ReadExactly(field);
                int w=BinaryPrimitives.ReadUInt16BigEndian(field);
                if(w is >=32 and <=4096 && h is >=32 and <=4096)return(w,h);
                break;
            }
            stream.Seek(length,SeekOrigin.Current);
        }
        throw new InvalidDataException("Invalid scan dimensions: "+path);
    }
}
