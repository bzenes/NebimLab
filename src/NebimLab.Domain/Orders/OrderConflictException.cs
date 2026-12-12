namespace NebimLab.Domain.Orders;

public sealed class OrderConflictException(string message) : Exception(message);
