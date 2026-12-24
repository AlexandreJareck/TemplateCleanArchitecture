#nullable enable
using System.IO.Compression;
using System.Security.Cryptography;
using Template.Application.Interfaces.Files;

namespace Template.Application.Services.Files;

/// <summary>
/// Server-side content checks of the Files module (FIL-002): magic-number sniffing must match the declared media type,
/// and stored bytes are verified by re-reading them and recomputing their SHA-256.
/// </summary>
public static class FileContent
{
    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    /// <summary>Whether the first bytes of a seekable stream match <paramref name="mediaType"/>; the position is restored.</summary>
    public static async Task<bool> MatchesAsync(Stream content, string mediaType, CancellationToken cancellationToken)
    {
        var expected = mediaType switch
        {
            "application/pdf" => PdfSignature,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
                or "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ZipSignature,
            "image/png" => PngSignature,
            "image/jpeg" => JpegSignature,
            _ => null
        };
        if (expected is null)
            return false;

        var position = content.Position;
        var buffer = new byte[expected.Length];
        var read = await content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        content.Position = position;
        return read == expected.Length && buffer.AsSpan().SequenceEqual(expected);
    }

    /// <summary>
    /// Stricter check of a person's upload (FIL-002): the signature must match, an Office file must be a readable package
    /// of the declared kind without macros, and text must hold no binary content.
    /// </summary>
    public static async Task<bool> MatchesUploadAsync(Stream content, string mediaType, CancellationToken cancellationToken) => mediaType switch
    {
        "text/plain" or "text/csv" => await IsTextAsync(content, cancellationToken),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" =>
            await MatchesAsync(content, mediaType, cancellationToken) && IsOfficePackage(content, "xl/workbook.xml"),
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" =>
            await MatchesAsync(content, mediaType, cancellationToken) && IsOfficePackage(content, "word/document.xml"),
        _ => await MatchesAsync(content, mediaType, cancellationToken)
    };

    /// <summary>Any single-byte or UTF-8 encoding is accepted; control characters other than tab, line and page breaks are not.</summary>
    private static async Task<bool> IsTextAsync(Stream content, CancellationToken cancellationToken)
    {
        var position = content.Position;
        var buffer = new byte[81920];
        var isText = true;
        int read;
        while (isText && (read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            isText = buffer.AsSpan(0, read).IndexOfAnyInRange((byte)0x00, (byte)0x08) < 0 && buffer.AsSpan(0, read).IndexOfAnyInRange((byte)0x0E, (byte)0x1F) < 0;
        content.Position = position;
        return isText;
    }

    private static bool IsOfficePackage(Stream content, string mainPart)
    {
        var position = content.Position;
        try
        {
            using var package = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            return package.GetEntry("[Content_Types].xml") is not null && package.GetEntry(mainPart) is not null
                && !package.Entries.Any(entry => entry.Name.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidDataException)
        {
            return false;
        }
        finally
        {
            content.Position = position;
        }
    }

    /// <summary>Re-reads the stored object and recomputes its length and SHA-256; <c>null</c> when it is missing.</summary>
    public static async Task<StoredContent?> MeasureAsync(IFileStorage storage, Guid fileId, CancellationToken cancellationToken)
    {
        await using var stream = await storage.OpenReadAsync(fileId, cancellationToken);
        if (stream is null)
            return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            length += read;
        }

        return new StoredContent(length, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }
}
