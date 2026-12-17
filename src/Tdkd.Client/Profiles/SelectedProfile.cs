namespace Tdkd.Client.Profiles;

/// <param name="Source">Where the choice comes from, worded for <c>tdkd status</c>.</param>
internal sealed record SelectedProfile(string Name, string Source);
