namespace TradingBot.Models
{
    public record TradeFill(
        string OrderId,
        decimal ExecutedQuantity,
        decimal AveragePrice,
        decimal Fee,
        string FeeAsset);
}
