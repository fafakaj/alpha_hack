namespace AlfaVovremya.Infrastructure.Documents;

internal sealed class PilotReadBudget
{
    public const int MaxCharacters = 50_000;
    public int RemainingCharacters { get; private set; } = MaxCharacters;
    private long remainingOcrPixels = 40_000_000;

    public void AcceptText(int length)
    {
        if (length > RemainingCharacters) throw new PilotReadException("text_limit");
        RemainingCharacters -= length;
    }

    public void ReserveRaster(long pixels)
    {
        if (pixels > remainingOcrPixels) throw new PilotReadException("total_pixel_limit");
        remainingOcrPixels -= pixels;
    }
}
