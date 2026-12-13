namespace IconStudio.Core;

/// <summary>Erreur destinée à l'utilisateur : le message est en français et compréhensible.</summary>
public sealed class IconStudioException(string message, Exception? inner = null) : Exception(message, inner);
