namespace Sample;

using CommonFeedModels.Enums;
using MessagePack;
using Sample.Orders;

public static class Program {
	public static void Main() {
		var order = new Order { Id = 42, Customer = "ada", Price = 9.5, Status = default(QuoteStatus) };
		var bytes = MessagePackSerializer.Serialize(order);
		var back = MessagePackSerializer.Deserialize<Order>(bytes);
		Console.WriteLine("Order " + back.Id + " for " + back.Customer + " at " + back.Price + ": " + bytes.Length + " bytes");
	}
}
