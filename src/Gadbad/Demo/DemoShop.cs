using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;

namespace Gadbad.Demo;

/// <summary>A tiny food stall API, so there is something to break before a real API is connected.</summary>
public static class DemoShop
{
    private sealed record Dish(int Id, string Name, int PriceInRupees, bool Available, string[] Tags);

    public sealed record OrderRequest(int DishId, int Quantity);

    private sealed record Order(int Id, string Dish, int Quantity, int TotalInRupees);

    private static readonly Dish[] Menu =
    [
        new(1, "Kathi roll", 90, true, ["wrap", "egg"]),
        new(2, "Jhalmuri", 30, true, ["puffed rice", "spicy"]),
        new(3, "Kosha mangsho", 260, true, ["mutton", "slow cooked"]),
        new(4, "Phuchka", 40, true, ["tangy", "six to a plate"]),
        new(5, "Mishti doi", 50, false, ["sweet", "clay cup"]),
    ];

    public static void Map(IEndpointRouteBuilder routes)
    {
        var placed = new ConcurrentDictionary<string, Order>();

        routes.MapGet("/", () => new { name = "Demo food stall", tryThese = new[] { "/menu", "/menu/1", "/orders/7/track" } });

        routes.MapGet("/menu", async () =>
        {
            await Task.Delay(Random.Shared.Next(40, 160));
            return new { stall = "Gariahat Corner", open = true, dishes = Menu };
        });

        routes.MapGet("/menu/{id:int}", async (int id) =>
        {
            await Task.Delay(Random.Shared.Next(30, 90));
            return Menu.FirstOrDefault(d => d.Id == id) is { } dish ? Results.Ok(dish) : Results.NotFound();
        });

        routes.MapPost("/orders", async (OrderRequest order, [FromHeader(Name = "Idempotency-Key")] string? key) =>
        {
            await Task.Delay(Random.Shared.Next(120, 320));
            if (order.Quantity < 1 || Menu.FirstOrDefault(d => d.Id == order.DishId) is not { } dish)
            {
                return Results.BadRequest(new { error = "Order at least one of a dish on the menu." });
            }

            var receipt = new Order(Random.Shared.Next(100, 999), dish.Name, order.Quantity, dish.PriceInRupees * order.Quantity);
            if (key is not null)
            {
                receipt = placed.GetOrAdd(key, receipt); // The same key is the same order, however often it arrives.
            }

            return Results.Created($"/orders/{receipt.Id}/track", receipt);
        });

        routes.MapGet("/orders/{id:int}/track", async (int id) =>
        {
            await Task.Delay(Random.Shared.Next(50, 200));
            return new { id, status = "On the way", minutesAway = Random.Shared.Next(3, 20), rider = new { name = "Bapi", rating = 4.7 } };
        });
    }
}
