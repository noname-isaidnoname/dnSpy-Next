/*
    Copyright (C) 2014-2019 de4dot@gmail.com

    This file is part of dnSpy

    dnSpy is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    dnSpy is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with dnSpy.  If not, see <http://www.gnu.org/licenses/>.
*/

using System;
using System.Runtime.InteropServices;

namespace DnSpy.Extension.AsmEditor.FastMetadata {
	static unsafe class NativeMemoryAllocator {
		public static void* Allocate(int size) {
			ArgumentOutOfRangeException.ThrowIfNegative(size);
			if (size == 0)
				return null;
			// NativeMemory.Alloc() doesn't zero the memory, but Marshal.AllocHGlobal() did.
			// Keep the old behaviour, some code relies on the memory being zeroed.
			var memory = NativeMemory.Alloc((nuint)size);
			NativeMemory.Clear(memory, (nuint)size);
			return memory;
		}

		public static void Free(void* memory, int size) {
			ArgumentOutOfRangeException.ThrowIfNegative(size);
			if (memory is null)
				return;
			NativeMemory.Free(memory);
		}
	}
}
