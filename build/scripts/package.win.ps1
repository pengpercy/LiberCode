Remove-Item -Path build\LiberCode\*.pdb -Force -ErrorAction SilentlyContinue
Compress-Archive -Path build\LiberCode -DestinationPath "build\LiberCode_${env:VERSION}.${env:RUNTIME}.zip" -Force
