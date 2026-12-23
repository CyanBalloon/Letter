. (Join-Path $PSScriptRoot 'common.ps1')
& npm.cmd run build
Assert-LetterExit 'frontend build'
& $dotnet run --project tests\desktop\Letter.Tests.csproj
Assert-LetterExit 'Graph and Windows integration tests'
& npm.cmd run test:ui
Assert-LetterExit 'browser tests'
