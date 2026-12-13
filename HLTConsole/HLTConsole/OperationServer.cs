using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;
using HLTStudio.Modules;
using HLTStudio.Operations;

namespace HLTStudio
{
	public static class OperationServer
	{
		public static Action<CodexService>[] GetOperations()
		{
			return new Action<CodexService>[]
			{
				//service => new Operation_Test().Run(service),
				service => new Operation_SmallWebAppGenerator().Run(service),
				service => new Operation_MediumWebAppGenerator().Run(service),
				service => new Operation_TechnicalBlogGenerator().Run(service),
				service => new Operation_TidelightWriter().Run(service),
			};
		}
	}
}
