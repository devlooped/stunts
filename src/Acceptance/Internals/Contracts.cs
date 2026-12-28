namespace Contracts;

internal interface ICounter
{
    int Read();
    int Count { get; internal set; }
}

internal class Counter
{
    internal Counter() { }
    internal virtual int Value { get; set; }
    internal virtual int Read() => -1;
    private protected virtual int Offset() => -1;
    public int Total() => Read() + Value + Offset();
}
