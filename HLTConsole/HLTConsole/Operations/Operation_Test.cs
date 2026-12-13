using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Modules;

namespace HLTStudio.Operations
{
	public class Operation_Test
	{
		public void Run(CodexService service)
		{
			service.Execute("テストとだけ出力して指示を終えてください。");
		}
	}
}
