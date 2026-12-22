using SqlLinqer.Modeling;

[SqlTable("Orders")]
public class Order : SqlLinqerPrimaryKeyObject<Order, int>
{
    [SqlPrimaryKey(dbGenerated: true), SqlColumn("id")]
    public int Id { get; set; }

    [SqlColumn("customer")]
    public string Customer { get; set; } = "";

    [SqlColumn("total")]
    public decimal Total { get; set; }
}
