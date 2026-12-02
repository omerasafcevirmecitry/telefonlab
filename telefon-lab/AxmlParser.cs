using System.Text;

namespace TelefonLab;

internal sealed record AxmlElement(string Name, Dictionary<string, string> Attributes);

/// <summary>
/// APK içindeki ikili (Axml) AndroidManifest.xml dosyasını okur.
/// Harici araca ihtiyaç duymaz; aapt2 kurulu olmayan makinelerde de çalışır.
/// </summary>
internal static class AxmlParser
{
    private const ushort TypeStringPool = 0x0001;
    private const ushort TypeResourceMap = 0x0180;
    private const ushort TypeStartElement = 0x0102;

    private const byte TypeReference = 0x01;
    private const byte TypeString = 0x03;
    private const byte TypeIntDec = 0x10;
    private const byte TypeIntHex = 0x11;
    private const byte TypeIntBoolean = 0x12;

    // android: öznitelik adlarının kaynak kimlikleri (aapt kaynak haritasıyla eşleşir)
    private static readonly Dictionary<uint, string> AttributeNames = new()
    {
        [0x01010000] = "theme",
        [0x01010001] = "label",
        [0x01010002] = "icon",
        [0x01010003] = "name",
        [0x01010006] = "permission",
        [0x01010009] = "protectionLevel",
        [0x0101000F] = "debuggable",
        [0x01010010] = "exported",
        [0x01010018] = "authorities",
        [0x01010024] = "value",
        [0x0101020C] = "minSdkVersion",
        [0x0101021B] = "versionCode",
        [0x0101021C] = "versionName",
        [0x01010270] = "targetSdkVersion",
        [0x01010271] = "maxSdkVersion",
        [0x0101021E] = "allowBackup",
        [0x010104EA] = "requestLegacyExternalStorage"
    };

    public static List<AxmlElement> ReadElements(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var data = buffer.ToArray();
        if (data.Length < 8 || BitConverter.ToUInt16(data, 0) != 0x0003)
            throw new InvalidDataException("AndroidManifest.xml ikili XML (AXML) biçiminde değil.");

        var end = Math.Min(data.Length, (int)BitConverter.ToUInt32(data, 4));
        var offset = (int)BitConverter.ToUInt16(data, 2);
        var strings = new List<string>();
        var resourceIds = Array.Empty<uint>();
        var elements = new List<AxmlElement>();

        while (offset + 8 <= end)
        {
            var type = BitConverter.ToUInt16(data, offset);
            var headerSize = BitConverter.ToUInt16(data, offset + 2);
            var size = (int)BitConverter.ToUInt32(data, offset + 4);
            if (size <= 0 || offset + size > end) break;

            switch (type)
            {
                case TypeStringPool:
                    strings = ReadStringPool(data, offset, headerSize, size);
                    break;
                case TypeResourceMap:
                {
                    var count = (size - headerSize) / 4;
                    resourceIds = new uint[count];
                    for (var i = 0; i < count; i++)
                        resourceIds[i] = BitConverter.ToUInt32(data, offset + headerSize + i * 4);
                    break;
                }
                case TypeStartElement:
                {
                    var element = ReadStartElement(data, offset, headerSize, strings, resourceIds);
                    if (element != null) elements.Add(element);
                    break;
                }
            }
            offset += size;
        }
        return elements;
    }

    private static AxmlElement? ReadStartElement(byte[] data, int chunk, int headerSize, List<string> strings, uint[] resourceIds)
    {
        var body = chunk + headerSize;
        var nameIndex = BitConverter.ToUInt32(data, body + 4);
        var attributeCount = BitConverter.ToUInt16(data, body + 12);
        var attributeStart = BitConverter.ToUInt16(data, body + 10);
        var elementName = StringAt(strings, nameIndex);
        if (elementName == null) return null;

        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < attributeCount; i++)
        {
            var attribute = body + attributeStart + i * 20;
            if (attribute + 20 > chunk + BitConverter.ToInt32(data, chunk + 4)) break;

            var nameIndexAttribute = BitConverter.ToUInt32(data, attribute + 4);
            var key = StringAt(strings, nameIndexAttribute);
            if (string.IsNullOrEmpty(key) && nameIndexAttribute < (uint)resourceIds.Length)
                AttributeNames.TryGetValue(resourceIds[nameIndexAttribute], out key);
            else if (!string.IsNullOrEmpty(key) && nameIndexAttribute < (uint)resourceIds.Length &&
                     AttributeNames.TryGetValue(resourceIds[nameIndexAttribute], out var mapped) &&
                     !mapped.Equals(key, StringComparison.OrdinalIgnoreCase))
                key = mapped;
            if (string.IsNullOrEmpty(key))
                key = "attr#" + nameIndexAttribute;

            var dataType = data[attribute + 7 + 8];
            var rawData = BitConverter.ToUInt32(data, attribute + 8 + 8);
            attributes[key!] = DescribeValue(dataType, rawData, strings);
        }
        return new AxmlElement(elementName, attributes);
    }

    private static string DescribeValue(byte dataType, uint data, List<string> strings) => dataType switch
    {
        TypeString => StringAt(strings, data) ?? "",
        TypeIntBoolean => data != 0 ? "true" : "false",
        TypeReference => "ref:0x" + data.ToString("x8"),
        TypeIntHex => "0x" + data.ToString("x8"),
        TypeIntDec => data.ToString(),
        _ => data.ToString()
    };

    private static string? StringAt(List<string> strings, uint index) =>
        index < (uint)strings.Count ? strings[(int)index] : null;

    private static List<string> ReadStringPool(byte[] data, int chunk, int headerSize, int size)
    {
        var count = (int)BitConverter.ToUInt32(data, chunk + 8);
        var utf8 = (BitConverter.ToUInt32(data, chunk + 16) & 0x100) != 0;
        var stringsStart = (int)BitConverter.ToUInt32(data, chunk + 20);
        var offsetsBase = chunk + headerSize;
        var list = new List<string>(Math.Max(0, count));
        for (var i = 0; i < count; i++)
        {
            var stringOffset = chunk + stringsStart + (int)BitConverter.ToUInt32(data, offsetsBase + i * 4);
            if (stringOffset < 0 || stringOffset >= chunk + size)
            {
                list.Add("");
                continue;
            }
            list.Add(utf8 ? ReadUtf8(data, stringOffset) : ReadUtf16(data, stringOffset));
        }
        return list;
    }

    private static string ReadUtf8(byte[] data, int offset)
    {
        // UTF-16 karakter sayısı, ardından UTF-8 bayt sayısı
        ReadUtf8Length(data, ref offset);
        var byteLength = ReadUtf8Length(data, ref offset);
        if (byteLength <= 0 || offset + byteLength > data.Length) return "";
        return Encoding.UTF8.GetString(data, offset, byteLength);
    }

    private static int ReadUtf8Length(byte[] data, ref int offset)
    {
        var value = data[offset++];
        if ((value & 0x80) == 0) return value;
        return ((value & 0x7F) << 8) | data[offset++];
    }

    private static string ReadUtf16(byte[] data, int offset)
    {
        int length = BitConverter.ToUInt16(data, offset);
        offset += 2;
        if ((length & 0x8000) != 0)
        {
            length = ((length & 0x7FFF) << 16) | BitConverter.ToUInt16(data, offset);
            offset += 2;
        }
        if (length <= 0 || offset + length * 2 > data.Length) return "";
        return Encoding.Unicode.GetString(data, offset, length * 2);
    }
}
