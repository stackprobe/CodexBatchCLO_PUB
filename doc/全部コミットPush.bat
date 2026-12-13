CALL C:\Dev\Factory\SetEnv.bat

C:\app\Annex\SubTools\Dev\SYNCCOPY D:\CodexBatchCLO_SmallWebAppGenerator\Output  D:\Dev\CodexBatchCLO_WebApp\Small
C:\app\Annex\SubTools\Dev\SYNCCOPY D:\CodexBatchCLO_MediumWebAppGenerator\Output D:\Dev\CodexBatchCLO_WebApp\Medium

CD /D D:\Dev || EXIT /B

commit *

TIMEOUT 2
