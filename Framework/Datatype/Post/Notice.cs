namespace RumDice.Framework;

public abstract class Notice(Connection connection, DateTimeOffset timestamp) : Post(connection, timestamp);
