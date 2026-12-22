namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>What a saved view of the Users page holds, to save it or to replace it.</summary>
/// <param name="Name">Its name, one per person.</param>
/// <param name="Query">The filters and the sort order, as the page writes them in its address.</param>
/// <param name="Layout">The columns, a JSON object the server does not read.</param>
/// <param name="IsShared">Whether everybody who can open the page sees it.</param>
public record SaveUserListViewRequest(string Name, string Query, string Layout, bool IsShared = false);
