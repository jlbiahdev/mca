namespace Styx.Application.HpcLite.Domain.Exceptions;

/// <summary>
/// Erreur liée au run (données, configuration du job) : le run passe à Failed et n'est pas repris.
/// Toute autre exception est traitée comme une erreur système : le run est remis en file.
/// </summary>
public class RunFailedException(string message, Exception? innerException = null)
    : Exception(message, innerException);
