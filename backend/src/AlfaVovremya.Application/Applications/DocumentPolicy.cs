using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Applications;

/// <summary>
/// Проверка загружаемых файлов: белый список расширений и MIME, лимит размера, сигнатура (magic bytes).
/// Имя файла очищается — в хранилище и логи не попадают пути и управляющие символы.
/// </summary>
public sealed class DocumentPolicy
{
    public const long MaxSizeBytes = 5 * 1024 * 1024;

    private static readonly Dictionary<string, string[]> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ["application/pdf"],
        [".csv"] = ["text/csv", "application/vnd.ms-excel", "text/plain"],
        [".txt"] = ["text/plain"],
    };

    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();

    public DocumentKind Validate(UploadedFile file)
    {
        if (file.Content.Length == 0) throw new DomainException("Файл пустой");
        if (file.Content.LongLength > MaxSizeBytes) throw new DomainException("Файл больше 5 МБ");

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedTypes.TryGetValue(extension, out var mimeTypes) || !mimeTypes.Contains(file.ContentType, StringComparer.OrdinalIgnoreCase))
            throw new DomainException("Допустимы только PDF, CSV или TXT (выгрузка 1С)");

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && !file.Content.AsSpan().StartsWith(PdfSignature))
            throw new DomainException("Содержимое файла не похоже на PDF");
        if (!extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && file.Content.Take(4096).Any(b => b == 0))
            throw new DomainException("Текстовый файл содержит двоичные данные");

        if (!extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && StatementParser.LooksLikeStatement(file.Content))
            return DocumentKind.BankStatement;
        var name = SafeName(file.FileName).ToLowerInvariant();
        return name.Contains("выписк") || name.Contains("statement") || name.Contains("1c") || name.Contains("1с")
            ? DocumentKind.BankStatement
            : DocumentKind.Other;
    }

    public string SafeName(string fileName)
    {
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(fileName);
        }
        catch (UriFormatException)
        {
            decoded = fileName;
        }
        var name = Path.GetFileName(decoded.Replace('\\', '/'));
        var cleaned = new string(name.Where(c => !char.IsControl(c) && c is not ('/' or ':' or '*' or '?' or '"' or '<' or '>' or '|')).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "document";
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }
}
