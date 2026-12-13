namespace CretFlow.Connectors.Authorization;

// How much of each event the flows of a connection read (REQ-007, REQ-032): Basic without the body, Full with it, for
// the detail level "full". A provider whose calendar permission does not depend on it ignores it.
public enum CalendarDetail
{
    Basic,
    Full,
}
