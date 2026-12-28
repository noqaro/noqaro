(comment) @comment
[
  (string)
  (raw_string)
] @string
(number) @number
(variable_name) @variable
(command_name) @function
(function_definition name: (word) @function)

[
  "if"
  "then"
  "elif"
  "else"
  "fi"
  "case"
  "esac"
  "for"
  "while"
  "in"
  "do"
  "done"
] @keyword.control

[
  "function"
  "local"
  "export"
  "readonly"
  "declare"
] @keyword
