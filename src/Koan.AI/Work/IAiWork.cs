namespace Koan.AI;

public interface IAiWork
{
}

public interface IAiWork<in TIn, TOut> : IAiWork
{
}

public interface IConfiguredAi
{
    static abstract void Configure();
}
