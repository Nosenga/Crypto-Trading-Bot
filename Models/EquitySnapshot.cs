namespace TradingBot.Models
{
    public class EquitySnapshot
    {
        public int Id { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public decimal TotalEquity { get; set; }
    }
}
