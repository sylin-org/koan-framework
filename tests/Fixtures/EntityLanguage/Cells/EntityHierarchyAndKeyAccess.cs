using Koan.Data.Abstractions;

public class Media : Entity
{
    public string Title { get; set; } = "";
}

public class Image : Media
{
    public int Width { get; set; }
}

public sealed class RawPhoto : Image
{
    public string Camera { get; set; } = "";
}

public sealed class Order : Entity<Guid>
{
    public string Number { get; set; } = "";
}

public static class EntityHierarchyAndKeyConsumer
{
    public static Task<IReadOnlyList<Media>> AllMedia() => Media.All();
    public static Task<Image?> GetImage(string id) => Image.Get(id);
    public static Task<RawPhoto?> GetRawPhoto(string id) => RawPhoto.Get(id);
    public static Task<long> CountRawPhotos() => RawPhoto.Count.Exact();
    public static Task<IReadOnlyList<RawPhoto>> QueryRawPhotos() => RawPhoto.Query(p => p.Width > 100);
    public static IBatchSet<RawPhoto> RawPhotoBatch() => RawPhoto.Batch();
    public static void RawPhotoLifecycle() => RawPhoto.Lifecycle.AfterUpsert(_ => { });
    public static Task<bool> RemoveRawPhoto(string id) => RawPhoto.Remove(id);
    public static Task<MutationResult<RawPhoto>> InsertRawPhoto(RawPhoto photo) => RawPhoto.Insert(photo);
    public static Task<RawPhoto> SaveRawPhoto(RawPhoto photo) => photo.Save();
    public static Task<MutationResult<RawPhoto>> SaveRawPhotoWithOutcome(RawPhoto photo) => photo.SaveWithOutcome();
    public static Task<bool> RemoveRawPhotoInstance(RawPhoto photo) => photo.Remove();

    public static Task<IReadOnlyList<Order>> AllOrders() => Order.All();
    public static Task<Order?> GetOrder(Guid id) => Order.Get(id);
    public static Task<long> CountOrders() => Order.Count.Exact();
    public static Task<IReadOnlyList<Order>> QueryOrders() => Order.Query(o => o.Number != "");
    public static IBatchSet<Order> OrderBatch() => Order.Batch();
    public static void OrderLifecycle() => Order.Lifecycle.AfterUpsert(_ => { });
    public static Task<bool> RemoveOrder(Guid id) => Order.Remove(id);
    public static Task<MutationResult<Order>> InsertOrder(Order order) => Order.Insert(order);
    public static Task<Order> SaveOrder(Order order) => order.Save();
    public static Task<MutationResult<Order>> SaveOrderWithOutcome(Order order) => order.SaveWithOutcome();
    public static Task<bool> RemoveOrderInstance(Order order) => order.Remove();
}
