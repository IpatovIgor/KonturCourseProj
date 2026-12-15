using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;

namespace HabitTracker.Tests;

// Подставляем ответы драйвера; выполнение запросов и откат транзакций проверяются на настоящей БД в интеграционных тестах.
internal sealed class MongoStub
{
    public Mock<IMongoDatabase> Database { get; } = new();
    public Mock<IMongoClient> Client { get; } = new();
    public Mock<IClientSessionHandle> Session { get; } = new();

    public MongoStub()
    {
        Database.SetupGet(x => x.Client).Returns(Client.Object);
        Client.Setup(x => x.StartSessionAsync(It.IsAny<ClientSessionOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Session.Object);
    }

    public void Transaction<TResult>() => Session.Setup(x => x.WithTransactionAsync(
        It.IsAny<Func<IClientSessionHandle, CancellationToken, Task<TResult>>>(),
        It.IsAny<TransactionOptions>(), It.IsAny<CancellationToken>()))
        .Returns((Func<IClientSessionHandle, CancellationToken, Task<TResult>> action,
            TransactionOptions _, CancellationToken ct) => action(Session.Object, ct));

    public CollectionStub<T> Collection<T>(string name)
    {
        var result = new CollectionStub<T>(Database.Object);
        Database.Setup(x => x.GetCollection<T>(name, It.IsAny<MongoCollectionSettings>())).Returns(result.Mock.Object);
        return result;
    }
}

internal sealed class CollectionStub<T>
{
    public Mock<IMongoCollection<T>> Mock { get; } = new();
    public Queue<T[]> Reads { get; } = new();
    public List<(BsonDocument Filter, BsonDocument Update)> Updates { get; } = [];
    public List<T> Inserted { get; } = [];
    public List<T> Replaced { get; } = [];
    public long MatchedCount { get; set; } = 1;
    public int ReadCount { get; private set; }

    public CollectionStub(IMongoDatabase database)
    {
        Mock.SetupGet(x => x.Database).Returns(database);
        Mock.SetupGet(x => x.DocumentSerializer).Returns(BsonSerializer.SerializerRegistry.GetSerializer<T>());
        Projection<BsonDocument>();
        Mock.Setup(x => x.FindAsync(It.IsAny<FilterDefinition<T>>(), It.IsAny<FindOptions<T, T>>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(Read()));
        Mock.Setup(x => x.FindAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<T>>(),
                It.IsAny<FindOptions<T, T>>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(Read()));
        Mock.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<T>>(), It.IsAny<UpdateDefinition<T>>(),
                It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
            .Returns((FilterDefinition<T> f, UpdateDefinition<T> u, UpdateOptions _, CancellationToken _) => Updated(f, u));
        Mock.Setup(x => x.UpdateOneAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<T>>(),
                It.IsAny<UpdateDefinition<T>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
            .Returns((IClientSessionHandle _, FilterDefinition<T> f, UpdateDefinition<T> u, UpdateOptions _, CancellationToken _) => Updated(f, u));
        Mock.Setup(x => x.InsertOneAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<T>(),
                It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback((IClientSessionHandle _, T item, InsertOneOptions _, CancellationToken _) => Inserted.Add(item))
            .Returns(Task.CompletedTask);
        Mock.Setup(x => x.ReplaceOneAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<T>>(), It.IsAny<T>(),
                It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()))
            .Callback((IClientSessionHandle _, FilterDefinition<T> _, T item, ReplaceOptions _, CancellationToken _) => Replaced.Add(item))
            .ReturnsAsync(new ReplaceOneResult.Acknowledged(1, 1, null));
    }

    private IAsyncCursor<T> Read()
    {
        ReadCount++;
        return Cursor(Reads.Count == 0 ? [] : Reads.Dequeue());
    }

    public void Projection<TResult>(params TResult[] items)
    {
        Mock.Setup(x => x.FindAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<T>>(),
                It.IsAny<FindOptions<T, TResult>>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(Cursor(items)));
        Mock.Setup(x => x.FindAsync(It.IsAny<FilterDefinition<T>>(), It.IsAny<FindOptions<T, TResult>>(),
                It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(Cursor(items)));
    }

    private Task<UpdateResult> Updated(FilterDefinition<T> filter, UpdateDefinition<T> update)
    {
        Updates.Add((Render(filter), Render(update)));
        return Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(MatchedCount, MatchedCount, null));
    }

    public static BsonDocument Render(FilterDefinition<T> filter) => filter.Render(Args());
    public static BsonDocument Render(UpdateDefinition<T> update) => update.Render(Args()).AsBsonDocument;
    private static RenderArgs<T> Args() => new(BsonSerializer.SerializerRegistry.GetSerializer<T>(), BsonSerializer.SerializerRegistry);

    public static IAsyncCursor<TResult> Cursor<TResult>(TResult[] items)
    {
        var cursor = new Mock<IAsyncCursor<TResult>>();
        cursor.SetupGet(x => x.Current).Returns(items);
        cursor.SetupSequence(x => x.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        cursor.SetupSequence(x => x.MoveNext(It.IsAny<CancellationToken>())).Returns(true).Returns(false);
        return cursor.Object;
    }
}
