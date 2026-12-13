using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.IO;
using System.Diagnostics;

namespace HLTStudio.Commons
{
	public class WorkingDir : IDisposable
	{
		public static RootInfo Root = null;

		public class RootInfo
		{
			public string Dir = null;

			public string GetDir()
			{
				if (this.Dir == null)
				{
					string dir = GetRootDir();

					SCommon.DeleteAndCreateDir(dir);

					this.Dir = dir;
				}
				return this.Dir;
			}

			public void Delete()
			{
				if (this.Dir != null)
				{
					try
					{
						//Directory.Delete(this.Dir, true); // del @ 2026.12.7
						SCommon.DeletePath(this.Dir);
					}
					catch (Exception ex)
					{
						ProcMain.WriteLog(ex);
					}

					this.Dir = null;
				}
			}
		}

		private static string GetRootDir()
		{
			return Path.Combine(GetTMPDir(), GetRootDirLocalName());
		}

		/// <summary>
		/// 空白を含まない安全な一時作業用ディレクトリのパスを取得する。
		/// Windows XP まではパスに 8.3 形式が使用され、標準的な環境では事実上空白を含まない状態が保たれていた。
		/// 既存コードに空白がないことを前提としているものがあるため一律に空白を含むパスを除外している。
		/// GetShortPathName は、短縮名になる保証が無いため使用しない。
		/// 権限の問題を避けるため C:\Windows\Temp などを避け、TMP TEMP 以外では ProgramData を候補とする。
		/// .bat でも問題なく扱えるように IsFairFullPath を満たすことを要件とする。(安全なパス)
		/// </summary>
		/// <returns>一時作業用ディレクトリのパス</returns>
		private static string GetTMPDir()
		{
			foreach (string envName in new string[] { "TMP", "TEMP", "ProgramData" })
			{
				string dir = Environment.GetEnvironmentVariable(envName);

				if (
					!string.IsNullOrEmpty(dir) &&
					SCommon.IsFairFullPath(dir) &&
					!dir.Contains('\u0020') && !dir.Contains('\u3000') && // 空白を含まないこと。(全角スペースもバッチファイルでは引数の区切り文字として扱われる場合がある)
					Directory.Exists(dir)
					)
					return dir;
			}
			throw new Exception("Environment variables TMP, TEMP, and ProgramData are incorrect");
		}

		private static string GetRootDirLocalName()
		{
			return $"HLT_{SCommon.GetULID()}-{Process.GetCurrentProcess().Id:X}";
		}

		private static ulong CtorCounter = 0;

		private string Dir = null;

		private string GetDir()
		{
			if (this.Dir == null)
			{
				if (Root == null)
					throw new Exception("Root is null");

				this.Dir = Path.Combine(Root.GetDir(), (CtorCounter++).ToString("x"));

				SCommon.CreateDir(this.Dir);
			}
			return this.Dir;
		}

		public string GetPath(string localName)
		{
			return Path.Combine(this.GetDir(), localName);
		}

		private ulong PathCounter = 0;

		public string MakePath()
		{
			return this.GetPath((this.PathCounter++).ToString("x"));
		}

		public void Dispose()
		{
			if (this.Dir != null)
			{
				try
				{
					//Directory.Delete(this.Dir, true); // del @ 2026.11.19
					SCommon.DeletePath(this.Dir);
				}
				catch (Exception ex)
				{
					ProcMain.WriteLog(ex);
				}

				this.Dir = null;
			}
		}

		/// <summary>
		/// 非常手段として一時作業ディレクトリを差し替える。
		/// 差し替え先のディレクトリは既に存在している必要がある。
		/// 指定したディレクトリはルートとして使用され、
		/// 個別の一時作業ディレクトリはその配下にユニークな名前で作成される。
		/// 従って "C:\\temp" のように広く利用されるディレクトリを指定してもよい。
		/// 使用例：WorkingDir.ChangeTMPDir("C:\\temp");
		/// </summary>
		/// <param name="dir">差し替え先ディレクトリ</param>
		public static void ChangeTMPDir(string dir)
		{
			dir = SCommon.MakeFullPath(dir);

			if (!Directory.Exists(dir))
				throw new Exception("no dir");

			if (Root.Dir != null)
				throw new Exception("Root.Dir is already created");

			dir = Path.Combine(dir, GetRootDirLocalName());

			SCommon.DeleteAndCreateDir(dir);

			Root.Dir = dir;
		}

		private static WorkingDir CommonWD = null;

		/// <summary>
		/// プロセス寿命の共通一時ディレクトリを返す。
		/// </summary>
		/// <returns>プロセス寿命の共通一時ディレクトリ</returns>
		public static string GetCommonDir()
		{
			if (CommonWD == null)
				CommonWD = new WorkingDir();

			return CommonWD.GetDir();
		}
	}
}
