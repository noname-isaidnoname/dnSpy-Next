using System;
using System.Collections;
using System.Collections.Generic;

namespace Mono.Debugger.Soft
{
	public class ArrayMirror : ObjectMirror, IEnumerable {

		int[] lengths;
		int[] lower_bounds;
		int rank;
		int length;

		internal ArrayMirror (VirtualMachine vm, long id) : base (vm, id) {
			length = -1;
		}

		internal ArrayMirror (VirtualMachine vm, long id, TypeMirror type, AppDomainMirror domain) : base (vm, id, type, domain) {
			length = -1;
		}

		public int Length {
			get {
				if (length == -1)
					InitializeLength ();

				return length;
			}
		}

		void InitializeLength () {
			GetLengths ();

			int l = lengths [0];

			for (int i = 1; i < Rank; i++) {
				l *= lengths [i];
			}
			length = l;
		}

		public int Rank {
			get {
				GetLengths ();

				return rank;
			}
		}

		public int GetLength (int dimension) {
			GetLengths ();

			if (dimension < 0 || dimension >= Rank)
				throw new ArgumentOutOfRangeException ("dimension");

			return lengths [dimension];
		}

		public int GetLowerBound (int dimension) {
			GetLengths ();

			if (dimension < 0 || dimension >= Rank)
				throw new ArgumentOutOfRangeException ("dimension");

			return lower_bounds [dimension];
		}

		void GetLengths () {
			if (lengths == null)
				lengths = vm.conn.Array_GetLength (id, out this.rank, out this.lower_bounds);
		}

		/// <summary>Converts per-dimension indices (using the array's lower bounds) to a flat element index.</summary>
		public int GetLinearIndex (params int[] indices) {
			GetLengths ();
			return DnSpy.Extension.Debugger.DebuggerArrayIndexMath.ToLinearIndex (lengths, lower_bounds, indices);
		}

		/// <summary>Gets an element by per-dimension indices (supports single and multi-dimensional arrays).</summary>
		public Value GetValue (params int[] indices) => this [GetLinearIndex (indices)];

		/// <summary>Sets an element by per-dimension indices (supports single and multi-dimensional arrays).</summary>
		public void SetValue (Value value, params int[] indices) => this [GetLinearIndex (indices)] = value;

		public Value this [int index] {
			get {
				// The debugger agent addresses array storage by flat (linearized) index; use
				// GetValue/SetValue for per-dimension coordinates.
				if (index < 0 || index > Length - 1)
					throw new IndexOutOfRangeException ();
				return vm.DecodeValue (vm.conn.Array_GetValues (id, index, 1) [0]);
			}
			set {
				if (index < 0 || index > Length - 1)
					throw new IndexOutOfRangeException ();
				vm.conn.Array_SetValues (id, index, new ValueImpl [] { vm.EncodeValue (value) });
			}
		}

		public IList<Value> GetValues (int index, int length) {
			if (index < 0 || index > Length - length)
				throw new IndexOutOfRangeException ();
			return vm.DecodeValues (vm.conn.Array_GetValues (id, index, length));
		}

		public void SetValues (int index, Value[] values) {
			if (values == null)
				throw new ArgumentNullException ("values");
			if (index < 0 || index > Length - values.Length)
				throw new IndexOutOfRangeException ();
			vm.conn.Array_SetValues (id, index, vm.EncodeValues (values));
		}

		public void SetByteValues (byte [] bytes)
		{
			if (bytes != null && bytes.Length != Length) {
				throw new IndexOutOfRangeException ();
			}
			vm.conn.ByteArray_SetValues (id, bytes);
		}

		IEnumerator IEnumerable.GetEnumerator ()
		{
			return new SimpleEnumerator (this);
		}

		internal class SimpleEnumerator : IEnumerator, ICloneable
		{
			ArrayMirror arr;
			int pos, length;

			public SimpleEnumerator (ArrayMirror arr)
			{
				this.arr = arr;
				this.pos = -1;
				this.length = arr.Length;
			}

			public object Current {
				get {
					if (pos < 0 )
						throw new InvalidOperationException ("Enumeration has not started.");
					if  (pos >= length)
						throw new InvalidOperationException ("Enumeration has already ended");
					return arr [pos];
				}
			}

			public bool MoveNext()
			{
				if (pos < length)
					pos++;
				if(pos < length)
					return true;
				else
					return false;
			}

			public void Reset()
			{
				pos = -1;
			}

			public object Clone ()
			{
				return MemberwiseClone ();
			}
		}
	}
}
