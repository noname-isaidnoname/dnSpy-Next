/*
	Copyright (c) 2015 Ki

	Permission is hereby granted, free of charge, to any person obtaining a copy
	of this software and associated documentation files (the "Software"), to deal
	in the Software without restriction, including without limitation the rights
	to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
	copies of the Software, and to permit persons to whom the Software is
	furnished to do so, subject to the following conditions:

	The above copyright notice and this permission notice shall be included in
	all copies or substantial portions of the Software.

	THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
	IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
	FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
	AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
	LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
	OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
	THE SOFTWARE.
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace DnSpy.Extension.BamlDecompiler.Baml {
	abstract class BamlNode {
		public BamlBlockNode Parent { get; set; } = null!;
		public abstract BamlRecordType Type { get; }
		public object Annotation { get; set; } = null!;

		public abstract BamlRecord Record { get; }

		public static bool IsHeader(BamlRecord rec) {
			switch (rec.Type) {
				case BamlRecordType.ConstructorParametersStart:
				case BamlRecordType.DocumentStart:
				case BamlRecordType.ElementStart:
				case BamlRecordType.KeyElementStart:
				case BamlRecordType.NamedElementStart:
				case BamlRecordType.PropertyArrayStart:
				case BamlRecordType.PropertyComplexStart:
				case BamlRecordType.PropertyDictionaryStart:
				case BamlRecordType.PropertyListStart:
				case BamlRecordType.StaticResourceStart:
					return true;
			}
			return false;
		}

		public static bool IsFooter(BamlRecord rec) {
			switch (rec.Type) {
				case BamlRecordType.ConstructorParametersEnd:
				case BamlRecordType.DocumentEnd:
				case BamlRecordType.ElementEnd:
				case BamlRecordType.KeyElementEnd:
				case BamlRecordType.PropertyArrayEnd:
				case BamlRecordType.PropertyComplexEnd:
				case BamlRecordType.PropertyDictionaryEnd:
				case BamlRecordType.PropertyListEnd:
				case BamlRecordType.StaticResourceEnd:
					return true;
			}
			return false;
		}

		public static bool IsMatchHeaderAndFooter(BamlRecord header, BamlRecord footer) {
			switch (header.Type) {
				case BamlRecordType.ConstructorParametersStart:
					return footer.Type == BamlRecordType.ConstructorParametersEnd;

				case BamlRecordType.DocumentStart:
					return footer.Type == BamlRecordType.DocumentEnd;

				case BamlRecordType.KeyElementStart:
					return footer.Type == BamlRecordType.KeyElementEnd;

				case BamlRecordType.PropertyArrayStart:
					return footer.Type == BamlRecordType.PropertyArrayEnd;

				case BamlRecordType.PropertyComplexStart:
					return footer.Type == BamlRecordType.PropertyComplexEnd;

				case BamlRecordType.PropertyDictionaryStart:
					return footer.Type == BamlRecordType.PropertyDictionaryEnd;

				case BamlRecordType.PropertyListStart:
					return footer.Type == BamlRecordType.PropertyListEnd;

				case BamlRecordType.StaticResourceStart:
					return footer.Type == BamlRecordType.StaticResourceEnd;

				case BamlRecordType.ElementStart:
				case BamlRecordType.NamedElementStart:
					return footer.Type == BamlRecordType.ElementEnd;
			}
			return false;
		}

		public static BamlNode Parse(BamlDocument document, CancellationToken token) {
			if (document.Count == 0)
				throw new InvalidDataException("BAML document is empty.");

			BamlBlockNode? root = null;
			BamlBlockNode? current = null;
			var stack = new Stack<BamlBlockNode>();

			for (int i = 0; i < document.Count; i++) {
				token.ThrowIfCancellationRequested();
				var record = document[i];

				if (IsHeader(record)) {
					var prev = current;

					current = new BamlBlockNode {
						Header = record
					};
					root ??= current;

					if (prev is not null) {
						prev.Children.Add(current);
						current.Parent = prev;
						stack.Push(prev);
					}
				}
				else if (IsFooter(record)) {
					if (current is null)
						throw new InvalidDataException($"Unexpected footer record {record.Type} at position {record.Position}.");

					while (!IsMatchHeaderAndFooter(current.Header, record)) {
						// End record can be omitted (sometimes).
						if (stack.Count == 0)
							throw new InvalidDataException($"Unexpected footer record {record.Type} at position {record.Position} (open block is {current.Type}).");
						current = stack.Pop();
					}
					current.Footer = record;
					if (stack.Count > 0)
						current = stack.Pop();
				}
				else {
					if (current is null)
						throw new InvalidDataException($"Record {record.Type} at position {record.Position} appears outside of a block.");
					current.Children.Add(new BamlRecordNode(record) { Parent = current });
				}
			}

			if (root is null)
				throw new InvalidDataException("BAML document contains no block records.");
			return root;
		}
	}

	sealed class BamlRecordNode : BamlNode {
		public override BamlRecord Record { get; }

		public override BamlRecordType Type => Record.Type;

		public BamlRecordNode(BamlRecord record) => Record = record;
	}

	sealed class BamlBlockNode : BamlNode {
		public BamlRecord Header { get; set; } = null!;
		public IList<BamlNode> Children { get; }
		public BamlRecord Footer { get; set; } = null!;

		public override BamlRecord Record => Header;
		public override BamlRecordType Type => Header.Type;

		public BamlBlockNode() => Children = new List<BamlNode>();
	}
}
