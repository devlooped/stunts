namespace Stunts
{
    partial class Stunt
    {
        static Stunt()
        {
            StuntFactory.Register(typeof(Stunt).Assembly, new DynamicStuntFactory());
            OnInitialized();
        }

        /// <summary>
        /// Invoked after the assembly's <see cref="IStuntFactory"/>
        /// is initialized.
        /// </summary>
        static partial void OnInitialized();
    }
}
