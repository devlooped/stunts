using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// The collection of behaviors of a <see cref="BehaviorPipeline"/>.
    /// </summary>
    /// <remarks>
    /// Implements <see cref="IList{T}"/>, <see cref="INotifyCollectionChanged"/>, and
    /// <see cref="ISupportInitialize"/> without per-mutation event allocations when no
    /// listener is attached, keeping an immutable <see cref="PipelineSnapshot"/> synchronized
    /// onto its owning <see cref="BehaviorPipeline"/> for single-hop lock-free execution.
    /// </remarks>
    sealed class BehaviorsCollection : IList<IStuntBehavior>, INotifyCollectionChanged, ISupportInitialize, ICloneable
    {
        readonly object sync = new();
        readonly BehaviorPipeline? owner;
        PipelineSnapshot snapshot = PipelineSnapshot.Empty;
        bool initializing;

        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public BehaviorsCollection() : this(owner: null) { }

        internal BehaviorsCollection(BehaviorPipeline? owner) => this.owner = owner;

        public BehaviorsCollection(IEnumerable<IStuntBehavior> collection)
            : this(collection, owner: null)
        {
        }

        internal BehaviorsCollection(IEnumerable<IStuntBehavior> collection, BehaviorPipeline? owner)
        {
            if (collection == null)
                throw new ArgumentNullException(nameof(collection));

            this.owner = owner;
            var items = collection switch
            {
                IStuntBehavior[] arr => arr.Length == 0 ? Array.Empty<IStuntBehavior>() : (IStuntBehavior[])arr.Clone(),
                ICollection<IStuntBehavior> col => CopyFromCollection(col),
                _ => collection.ToArray(),
            };

            if (items.Length > 0)
                Publish(new PipelineSnapshot(items));
        }

        void Publish(PipelineSnapshot next)
        {
            Volatile.Write(ref snapshot, next);
            owner?.PublishSnapshot(next);
        }

        static IStuntBehavior[] CopyFromCollection(ICollection<IStuntBehavior> collection)
        {
            var count = collection.Count;
            if (count == 0)
                return Array.Empty<IStuntBehavior>();

            var copy = new IStuntBehavior[count];
            collection.CopyTo(copy, 0);
            return copy;
        }

        public PipelineSnapshot Snapshot => Volatile.Read(ref snapshot);

        public int Count => Snapshot.Behaviors.Length;

        public bool IsReadOnly => false;

        public IStuntBehavior this[int index]
        {
            get
            {
                var items = Snapshot.Behaviors;
                if ((uint)index >= (uint)items.Length)
                    throw new ArgumentOutOfRangeException(nameof(index));
                return items[index];
            }
            set
            {
                IStuntBehavior oldItem;
                NotifyCollectionChangedEventHandler? handler;
                lock (sync)
                {
                    var items = snapshot.Behaviors;
                    if ((uint)index >= (uint)items.Length)
                        throw new ArgumentOutOfRangeException(nameof(index));

                    oldItem = items[index];
                    var copy = (IStuntBehavior[])items.Clone();
                    copy[index] = value;
                    Publish(new PipelineSnapshot(copy));
                    handler = initializing ? null : CollectionChanged;
                }

                handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Replace, value, oldItem, index));
            }
        }

        public void Add(IStuntBehavior item)
        {
            int index;
            NotifyCollectionChangedEventHandler? handler;
            lock (sync)
            {
                var items = snapshot.Behaviors;
                index = items.Length;
                var copy = new IStuntBehavior[index + 1];
                if (index > 0)
                    Array.Copy(items, copy, index);
                copy[index] = item;
                Publish(new PipelineSnapshot(copy));
                handler = initializing ? null : CollectionChanged;
            }

            handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
        }

        public void Insert(int index, IStuntBehavior item)
        {
            NotifyCollectionChangedEventHandler? handler;
            lock (sync)
            {
                var items = snapshot.Behaviors;
                if ((uint)index > (uint)items.Length)
                    throw new ArgumentOutOfRangeException(nameof(index));

                var copy = new IStuntBehavior[items.Length + 1];
                if (index > 0)
                    Array.Copy(items, 0, copy, 0, index);
                copy[index] = item;
                if (index < items.Length)
                    Array.Copy(items, index, copy, index + 1, items.Length - index);

                Publish(new PipelineSnapshot(copy));
                handler = initializing ? null : CollectionChanged;
            }

            handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
        }

        public bool Remove(IStuntBehavior item)
        {
            int index;
            NotifyCollectionChangedEventHandler? handler;
            lock (sync)
            {
                var items = snapshot.Behaviors;
                index = Array.IndexOf(items, item);
                if (index < 0)
                    return false;

                RemoveAtLocked(items, index);
                handler = initializing ? null : CollectionChanged;
            }

            handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, item, index));
            return true;
        }

        public void RemoveAt(int index)
        {
            IStuntBehavior removed;
            NotifyCollectionChangedEventHandler? handler;
            lock (sync)
            {
                var items = snapshot.Behaviors;
                if ((uint)index >= (uint)items.Length)
                    throw new ArgumentOutOfRangeException(nameof(index));

                removed = items[index];
                RemoveAtLocked(items, index);
                handler = initializing ? null : CollectionChanged;
            }

            handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        }

        void RemoveAtLocked(IStuntBehavior[] items, int index)
        {
            if (items.Length == 1)
            {
                Publish(PipelineSnapshot.Empty);
                return;
            }

            var copy = new IStuntBehavior[items.Length - 1];
            if (index > 0)
                Array.Copy(items, 0, copy, 0, index);
            if (index < copy.Length)
                Array.Copy(items, index + 1, copy, index, copy.Length - index);

            Publish(new PipelineSnapshot(copy));
        }

        public void Clear()
        {
            NotifyCollectionChangedEventHandler? handler;
            lock (sync)
            {
                Publish(PipelineSnapshot.Empty);
                handler = initializing ? null : CollectionChanged;
            }

            handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public bool Contains(IStuntBehavior item) => Array.IndexOf(Snapshot.Behaviors, item) >= 0;

        public int IndexOf(IStuntBehavior item) => Array.IndexOf(Snapshot.Behaviors, item);

        public void CopyTo(IStuntBehavior[] array, int arrayIndex)
            => Snapshot.Behaviors.CopyTo(array, arrayIndex);

        public IEnumerator<IStuntBehavior> GetEnumerator()
            => ((IEnumerable<IStuntBehavior>)Snapshot.Behaviors).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void BeginInit()
        {
            lock (sync)
                initializing = true;
        }

        public void EndInit()
        {
            NotifyCollectionChangedEventHandler? handler;
            lock (sync)
            {
                initializing = false;
                handler = CollectionChanged;
            }

            handler?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public object Clone() => new BehaviorsCollection(Snapshot.Behaviors);
    }
}
