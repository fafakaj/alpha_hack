using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AlfaVovremya.Application.Feed;

/// <summary>
/// Контрольная группа пилота: компании, которым карточку радара не показываем, чтобы измерить дополнительность —
/// взяли бы они овердрафт и без подсказки банка. Группа детерминированная: SHA-256 от ИНН, корзина 0–99,
/// первые <see cref="Percent"/> корзин — холдаут. Та же компания всегда в той же группе, хранить разметку не нужно.
/// Демо-компании стенда попадают в корзины 34–60 — сюжеты не меняются.
/// </summary>
public sealed class RadarControlGroup(int percent = RadarControlGroup.DefaultPercent)
{
    public const int DefaultPercent = 10;

    public int Percent { get; } = percent is >= 0 and <= 100 ? percent : throw new ArgumentOutOfRangeException(nameof(percent));

    public bool IsHoldout(string inn) => Bucket(inn) < Percent;

    public static int Bucket(string inn) =>
        (int)(BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(inn))) % 100);
}
