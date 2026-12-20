namespace RumDice.Framework;

public abstract class Request(Connection connection, DateTimeOffset timestamp) : Post(connection, timestamp);
