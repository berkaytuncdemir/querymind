using QueryMind.Domain.Common;

namespace QueryMind.Domain.Tests;

public sealed class CommonTests
{
    [Theory]
    [InlineData("orders", "orders")]
    [InlineData("order_items2", "order_items2")]
    [InlineData("Orders", "\"Orders\"")]
    [InlineData("order", "\"order\"")]
    [InlineData("user", "\"user\"")]
    [InlineData("2fa", "\"2fa\"")]
    [InlineData("with space", "\"with space\"")]
    [InlineData("quo\"te", "\"quo\"\"te\"")]
    public void Quotes_identifiers_like_postgres(string identifier, string expected)
    {
        Assert.Equal(expected, SqlIdentifier.Quote(identifier));
    }

    [Theory]
    [InlineData("orders", "public", "orders")]
    [InlineData("Sales.Orders", "sales", "orders")]
    [InlineData("\"Sales\".\"Order Items\"", "Sales", "Order Items")]
    [InlineData("db.app.\"a.b\"", "app", "a.b")]
    public void Parses_relation_names(string text, string schema, string name)
    {
        RelationName relation = RelationName.Parse(text);

        Assert.Equal(schema, relation.Schema);
        Assert.Equal(name, relation.Name);
    }

    [Theory]
    [InlineData("a..b")]
    [InlineData("\"open")]
    [InlineData("a.b.c.d")]
    public void Rejects_invalid_relation_names(string text)
    {
        Assert.Throws<DomainException>(() => RelationName.Parse(text));
    }

    [Fact]
    public void Relation_names_have_value_semantics()
    {
        Assert.Equal(new RelationName("public", "orders"), RelationName.Create(null, "orders"));
        Assert.NotEqual(new RelationName("public", "orders"), new RelationName("public", "Orders"));
        Assert.Equal("sales.\"Order\"", new RelationName("sales", "Order").ToString());
        Assert.Throws<DomainException>(() => new RelationName(" ", "x"));
        Assert.Throws<DomainException>(() => new RelationName("x", ""));
    }
}
