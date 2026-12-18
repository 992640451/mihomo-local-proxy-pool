import { AUTOMATION_COMMANDS, AUTOMATION_USAGE, runAutomation } from './scripts/automation-cli.mjs'

const [command,...args] = process.argv.slice(2)
if (!AUTOMATION_COMMANDS.has(command)) {
  console.log(AUTOMATION_USAGE.replaceAll('4173','29780'))
  if (command && command !== '--help') process.exitCode = 1
} else {
  try {
    // Do not silently inherit a Docker target from an existing shell.
    process.exitCode = await runAutomation(command,args,{env:{...process.env,PPM_API_URL:'http://127.0.0.1:29780'}})
  } catch (error) { console.error(error.message); process.exitCode = 1 }
}
