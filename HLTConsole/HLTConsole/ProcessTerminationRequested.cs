using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace HLTStudio
{
	public class ProcessTerminationRequested : Exception
	{
		public ProcessTerminationRequested(string message)
			: base(message)
		{ }
	}
}
