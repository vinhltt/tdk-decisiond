namespace Tdkd.Client.Commands;

/// <summary>Who the caller wants to be asked, apart from the model, which is a part of the request.</summary>
/// <param name="Provider">Value of <c>--provider</c>; null leaves the choice to the list or the default of the profile.</param>
/// <param name="Profile">Value of <c>--profile</c>; null uses the profile of the directory.</param>
/// <param name="NoFallback">Of a list, only the first entry may be asked.</param>
internal sealed record DecisionTarget(string? Provider, string? Profile, bool NoFallback);
