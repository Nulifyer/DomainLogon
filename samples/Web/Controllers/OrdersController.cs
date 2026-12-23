using Microsoft.AspNetCore.Mvc;
using DomainLogon.Files;
using SqlLinqer;
using SqlLinqer.Connections;

public class OrdersController(BaseConnector db, DomainFileSystem shares, IConfiguration config) : Controller
{
    [HttpGet("/orders")]
    public async Task<IActionResult> Index(string? customer, CancellationToken cancellationToken)
    {
        var query = Order.BeginSelect(db).SelectRootColumns();
        if (!string.IsNullOrWhiteSpace(customer))
            query.Where(order => order.Customer, customer, SqlOp.EQ);

        var response = await query
            .OrderBy(order => order.Id, SqlDir.ASC)
            .ExecuteAsync(cancellationToken: cancellationToken);
        return Json(response.GetResultOrThrow());
    }

    [HttpPost("/orders")]
    public async Task<IActionResult> Create(string customer, decimal total, CancellationToken cancellationToken)
    {
        var order = new Order { Customer = customer, Total = total };
        var response = await order.BeginInsertAuto(db).ExecuteAsync(cancellationToken: cancellationToken);
        response.GetResultOrThrow();
        order.Id = response.TouchedPrimaryKeys.Single();
        return Json(order);
    }

    [HttpPost("/orders/export")]
    public async Task<IActionResult> Export(CancellationToken cancellationToken)
    {
        var response = await Order.BeginSelect(db)
            .SelectRootColumns()
            .OrderBy(order => order.Id, SqlDir.ASC)
            .ExecuteAsync(cancellationToken: cancellationToken);
        var lines = response.GetResultOrThrow().Select(order => FormattableString.Invariant($"{order.Customer},{order.Total}"));

        var path = DomainPath.Combine(config.GetValue<string>("app_settings:export_folder")!, "orders.csv");
        await shares.File.WriteAllTextAsync(path, string.Join("\n", lines));
        return Ok();
    }
}
