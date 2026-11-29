using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// The collection of behaviors of a <see cref="BehaviorPipeline"/>.
    /// </summary>
    /// <remarks>
    /// Beyond the typical usage as an <see cref="ObservableCollection{T}"/>, this 
    /// collection implements <see cref="ISupportInitialize"/> to allow adding behaviors 
    /// in batches to optimize the change notifications performance. When 
    /// <see cref="ISupportInitialize.BeginInit"/> is invoked, collection change notifications 
    /// will be suspended entirely, and when the subsequent <see cref="ISupportInitialize.EndInit"/> 
    /// is invoked, a single notification with <see cref="NotifyCollectionChangedAction.Reset"/> 
    /// will be raised instead.
    /// </remarks>
    class BehaviorsCollection : ObservableCollection<IStuntBehavior>, ISupportInitialize, ICloneable
    {
        readonly object sync = new();
        IStuntBehavior[] snapshot = Array.Empty<IStuntBehavior>();
        bool initializing;

        /// <inheritdoc/>
        public BehaviorsCollection() { }

        /// <inheritdoc/>
        public BehaviorsCollection(IEnumerable<IStuntBehavior> collection) : base(collection)
            => snapshot = CopyItems();

        /// <summary>
        /// Gets a lock-free snapshot of the current behaviors for pipeline execution.
        /// </summary>
        public IStuntBehavior[] Snapshot => Volatile.Read(ref snapshot);

        /// <summary>
        /// Suspends collection change notifications until <see cref="EndInit"/> is called.
        /// </summary>
        public void BeginInit() => initializing = true;

        /// <summary>
        /// Creates a copy of the collection.
        /// </summary>
        public object Clone() => new BehaviorsCollection(Snapshot);

        /// <summary>
        /// Raises a single collection change notification with 
        /// <see cref="NotifyCollectionChangedAction.Reset"/> and resumes 
        /// normal collection change notifications afterwards.
        /// </summary>
        public void EndInit()
        {
            initializing = false;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        protected override void InsertItem(int index, IStuntBehavior item)
        {
            lock (sync)
                base.InsertItem(index, item);
        }

        protected override void RemoveItem(int index)
        {
            lock (sync)
                base.RemoveItem(index);
        }

        protected override void SetItem(int index, IStuntBehavior item)
        {
            lock (sync)
                base.SetItem(index, item);
        }

        protected override void MoveItem(int oldIndex, int newIndex)
        {
            lock (sync)
                base.MoveItem(oldIndex, newIndex);
        }

        protected override void ClearItems()
        {
            lock (sync)
                base.ClearItems();
        }

        /// <summary>
        /// Updates the snapshot and, unless <see cref="BeginInit"/> is active, raises collection change notifications.
        /// </summary>
        protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
        {
            Volatile.Write(ref snapshot, CopyItems());

            if (!initializing)
                base.OnCollectionChanged(e);
        }

        IStuntBehavior[] CopyItems()
        {
            var count = Items.Count;
            if (count == 0)
                return Array.Empty<IStuntBehavior>();

            var copy = new IStuntBehavior[count];
            Items.CopyTo(copy, 0);
            return copy;
        }
    }
}
