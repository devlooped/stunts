using System;

namespace Stunts
{
    static class StuntRequest
    {
        // Whether the candidate is assignable to the primary type and every additional interface.
        internal static bool AssignableToAll(Type candidate, Type primary, Type[] interfaces)
        {
            if (!primary.IsAssignableFrom(candidate))
                return false;

            for (var i = 0; i < interfaces.Length; i++)
            {
                if (!interfaces[i].IsAssignableFrom(candidate))
                    return false;
            }

            return true;
        }

        // Whether a pipeline requested for the stunt type belongs to the stunt asked for. A delegate
        // stunt is the generated class the delegate binds, which implements none of the requested types.
        internal static bool Matches(Type candidate, Type primary, Type[] interfaces)
            => typeof(Delegate).IsAssignableFrom(primary) || AssignableToAll(candidate, primary, interfaces);
    }
}
