using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text;

namespace BrowserRouter;

/// <summary>
/// Cible d'un raccourci .lnk, lue dans le fichier (format MS-SHLLINK) : pas de COM, compatible Native AOT.
/// Chemin pris dans LinkInfo (LocalBasePath + CommonPathSuffix), sinon dans le bloc
/// EnvironmentVariableDataBlock (ex. %ProgramFiles%\App\App.exe). Un raccourci sans chemin de fichier
/// (application du Store, dossier spécial…) n'a pas de cible : null.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShellLink
{
    private const int HeaderSize = 0x4C;
    private static readonly Guid LinkClsid = new("00021401-0000-0000-c000-000000000046");

    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint IsUnicode = 0x80;
    /// <summary>HasName, HasRelativePath, HasWorkingDir, HasArguments, HasIconLocation : chaînes StringData, dans l'ordre.</summary>
    private static readonly uint[] StringDataFlags = [0x4, 0x8, 0x10, 0x20, 0x40];

    private const uint VolumeIdAndLocalBasePath = 0x1;
    private const uint EnvironmentVariableDataBlockSignature = 0xA0000001;
    private const int EnvironmentVariableDataBlockSize = 0x314;

    /// <exception cref="InvalidDataException">Le fichier n'est pas un raccourci valide.</exception>
    public static string? ReadTarget(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length < HeaderSize || UInt32(data, 0) != HeaderSize || new Guid(data.Slice(4, 16)) != LinkClsid)
                throw new InvalidDataException("Ce fichier n'est pas un raccourci Windows (.lnk).");

            uint flags = UInt32(data, 20);
            int position = HeaderSize;
            if ((flags & HasLinkTargetIdList) != 0)
                position += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);

            string? target = null;
            if ((flags & HasLinkInfo) != 0)
            {
                int size = (int)UInt32(data, position);
                target = ReadLinkInfoPath(data.Slice(position, size));
                position += size;
            }

            int charSize = (flags & IsUnicode) != 0 ? 2 : 1;
            foreach (uint flag in StringDataFlags)
            {
                if ((flags & flag) != 0)
                    position += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[position..]) * charSize;
            }

            return string.IsNullOrEmpty(target) ? ReadEnvironmentTarget(data[position..]) : target;
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new InvalidDataException("Raccourci .lnk tronqué ou invalide.");
        }
    }

    /// <summary>LocalBasePath + CommonPathSuffix (Unicode si présents, ANSI sinon) ; null pour un partage réseau.</summary>
    private static string? ReadLinkInfoPath(ReadOnlySpan<byte> info)
    {
        uint headerSize = UInt32(info, 4);
        if ((UInt32(info, 8) & VolumeIdAndLocalBasePath) == 0)
            return null;
        if (headerSize >= 0x24)
            return ReadUtf16(info[(int)UInt32(info, 28)..]) + ReadUtf16(info[(int)UInt32(info, 32)..]);
        return ReadAnsi(info[(int)UInt32(info, 16)..]) + ReadAnsi(info[(int)UInt32(info, 24)..]);
    }

    /// <summary>Bloc EnvironmentVariableDataBlock de ExtraData : TargetUnicode, variables développées.</summary>
    private static string? ReadEnvironmentTarget(ReadOnlySpan<byte> extraData)
    {
        while (extraData.Length >= 8)
        {
            int size = (int)UInt32(extraData, 0);
            if (size < 8)
                break; // TerminalBlock
            if (UInt32(extraData, 4) == EnvironmentVariableDataBlockSignature && size >= EnvironmentVariableDataBlockSize)
            {
                string target = ReadUtf16(extraData.Slice(8 + 260, 520));
                return target.Length == 0 ? null : Environment.ExpandEnvironmentVariables(target);
            }
            extraData = extraData[size..];
        }
        return null;
    }

    private static uint UInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private static string ReadUtf16(ReadOnlySpan<byte> data)
    {
        int length = 0;
        while (length + 1 < data.Length && (data[length] != 0 || data[length + 1] != 0))
            length += 2;
        return Encoding.Unicode.GetString(data[..length]);
    }

    private static unsafe string ReadAnsi(ReadOnlySpan<byte> data)
    {
        int length = data.IndexOf((byte)0);
        if (length < 0)
            length = data.Length;
        if (length == 0)
            return "";
        // Page de code ANSI du système (CP_ACP) : InvariantGlobalization n'embarque pas les pages de code.
        fixed (byte* bytes = data)
        {
            int chars = NativeMethods.MultiByteToWideChar(NativeMethods.CP_ACP, 0, bytes, length, null, 0);
            if (chars <= 0)
                return Encoding.Latin1.GetString(data[..length]);
            var buffer = new char[chars];
            fixed (char* output = buffer)
                NativeMethods.MultiByteToWideChar(NativeMethods.CP_ACP, 0, bytes, length, output, chars);
            return new string(buffer);
        }
    }
}
