namespace BlinkSyncLib;

public class OperationEventArgs : EventArgs
{
    public required OperationType OperationType { get; set; }
    public required string Name { get; set; }
}
