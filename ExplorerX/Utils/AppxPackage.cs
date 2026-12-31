using ExplorerX.Shell32;
using System;
using System.IO;
using System.Runtime.InteropServices;
using static ExplorerX.Win32.Win32Interop;

namespace ExplorerX.Utils;

public class AppxPackage {
	/// <summary>Win32 ERROR_INSUFFICIENT_BUFFER：定尺调用（空缓冲 + len=0）的正常返回值</summary>
	private const int ErrorInsufficientBuffer = 122;

	private AppxPackage(string fullName) {
		FullName = fullName;
	}

	public string FullName { get; }

	public string? FullPath { get; private set; }
	public Version? Version { get; private set; }

	public static string? GetFullPathByPackageName(string fullName) {
		var res = OpenPackageInfoByFullName(fullName, 0, out var pInfo);
		if (res != 0) {
			return null;
		}
		if (pInfo != IntPtr.Zero) {
			var infoBuffer = IntPtr.Zero;
			try {
				var len = 0;
				res = GetPackageInfo(pInfo, PackageConstants.InformationBasic, ref len, IntPtr.Zero, out _);
				// Win32 定尺约定：缓冲区不足返回 ERROR_INSUFFICIENT_BUFFER(122) 且回填所需大小，需分配后二次调用
				// （原实现把 122 当失败直接 return null，二次调用永远不可达，UWP 图标 100% 加载失败）
				if (res != 0 && res != ErrorInsufficientBuffer) {
					return null;
				}

				if (len > 0) {
					infoBuffer = Marshal.AllocHGlobal(len);
					res = GetPackageInfo(pInfo, PackageConstants.InformationBasic, ref len, infoBuffer, out _);
					if (res != 0) {
						return null;
					}

					return Marshal.PtrToStringUni(Marshal.PtrToStructure<PackageInfo>(infoBuffer).path);
				}
			} finally {
				if (infoBuffer != IntPtr.Zero) {
					Marshal.FreeHGlobal(infoBuffer);
				}
				ClosePackageInfo(pInfo);
			}
		}
		return null;
	}

	/// <summary>
	/// 找到大于给定大小的最大图片，例如给定大小为90，但是有10,30,80,100,120几种大小，就返回100的那张
	/// </summary>
	/// <param name="fullPath"></param>
	/// <param name="resourceName"></param>
	/// <param name="desireSize"></param>
	/// <returns></returns>
	/// <exception cref="ArgumentNullException"></exception>
	public static string? FindMinimumQualifiedImagePath(string fullPath, string resourceName, int desireSize) {
		if (resourceName == null) {
			throw new ArgumentNullException(nameof(resourceName));
		}

		// ReSharper disable once StringLiteralTypo
		const string sizeToken = ".targetsize-";
		var name = Path.GetFileNameWithoutExtension(resourceName);
		var ext = Path.GetExtension(resourceName);
		var nowSize = int.MaxValue;
		string? result = null;
		foreach (var filePath in Directory.EnumerateFiles(Path.Combine(fullPath, Path.GetDirectoryName(resourceName)!), name + sizeToken + "*" + ext)) {
			var fileName = Path.GetFileNameWithoutExtension(filePath);
			var pos = fileName.IndexOf(sizeToken, StringComparison.Ordinal) + sizeToken.Length;
			var sizeText = fileName[pos..];
			if (int.TryParse(sizeText, out var actualSize) && actualSize >= desireSize && actualSize < nowSize) {
				nowSize = actualSize;
				result = filePath;
			}
		}
		return result;
	}
}