using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Applications;

/// <summary>
/// Проверка загружаемых файлов: белый список расширений и MIME, лимит размера, сигнатура (magic bytes).
/// Выписка — выгрузка 1С или CSV; остальные документы по запросу аналитика — PDF, сканы и фото (JPG, PNG).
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
        [".jpg"] = ["image/jpeg"],
        [".jpeg"] = ["image/jpeg"],
        [".png"] = ["image/png"],
    };

    /// <summary>Двоичные форматы и их сигнатуры; остальные допустимые — текст.</summary>
    private static readonly Dictionary<string, (byte[] Signature, string Name)> BinaryTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ("%PDF-"u8.ToArray(), "PDF"),
        [".jpg"] = ([0xFF, 0xD8, 0xFF], "JPG"),
        [".jpeg"] = ([0xFF, 0xD8, 0xFF], "JPG"),
        [".png"] = ([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "PNG"),
    };

    /// <summary>Документ к траншу — договор, счёт или акт: только PDF и сканы, выписки и таблицы сюда не подходят.</summary>
    public void ValidateScan(UploadedFile file)
    {
        if (!BinaryTypes.ContainsKey(Path.GetExtension(file.FileName)))
            throw new DomainException("К траншу прикладывается PDF, JPG или PNG — договор, счёт или акт");
        Validate(file);
    }

    public DocumentKind Validate(UploadedFile file)
    {
        if (file.Length == 0) throw new DomainException("Файл пустой");
        if (file.Length > MaxSizeBytes) throw new DomainException("Файл больше 5 МБ");

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedTypes.TryGetValue(extension, out var mimeTypes) || !mimeTypes.Contains(file.ContentType, StringComparer.OrdinalIgnoreCase))
            throw new DomainException("Допустимы PDF, JPG, PNG (сканы и фото документов) или выписка 1С (.txt) и CSV");

        var head = StatementParser.Preview(file);
        if (BinaryTypes.TryGetValue(extension, out var binary))
        {
            if (!head.AsSpan().StartsWith(binary.Signature))
                throw new DomainException($"Содержимое файла не похоже на {binary.Name}");
        }
        else
        {
            if (Array.IndexOf(head, (byte)0) >= 0)
                throw new DomainException("Текстовый файл содержит двоичные данные");
            if (StatementParser.LooksLikeStatement(head))
                return DocumentKind.BankStatement;
        }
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
