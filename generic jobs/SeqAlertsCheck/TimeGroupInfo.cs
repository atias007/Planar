namespace SeqAlertsCheck;
#pragma warning disable SA1313 // Parameter names should begin with lower-case letter
public record TimeGroupInfo(string Key, TimeSpan TimeGroup, DateTime LastUpdate)
{
    public bool Expire => LastUpdate.AddHours(1) <= DateTime.Now;
}
